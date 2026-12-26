using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Suite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Integration;

/// <summary>
/// Sends the pending webhook deliveries of the outbox (Standard Webhooks): <c>POST</c> of the CloudEvent with the
/// <c>webhook-id</c> (the same on every attempt), <c>webhook-timestamp</c> and <c>webhook-signature</c> headers, 10 seconds
/// per attempt and no redirects. A 2xx answer is delivered. A 5xx answer, a timeout or a connection failure is tried
/// again after about 5 s, 1 min, 5 min, 30 min, 2 h, 6 h and 15 h (±20 %); after that the delivery has failed. Other
/// answers are not retried, and <c>410 Gone</c> turns the endpoint off.
/// </summary>
public sealed class WebhookDispatcher(
    IDbContextFactory<HandoverDbContext> dbFactory,
    IHttpClientFactory clients,
    IDataProtectionProvider protection,
    TimeProvider time,
    SuiteSettings suite,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    public const string ClientName = "webhooks";
    public const string ProtectorPurpose = "HandoverLog.Webhooks.Secret.v1";

    /// <summary>The waits after the first, second, … failed attempt.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
    [
        TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(15),
    ];

    private const int Batch = 20;

    /// <summary>The wait after the given number of failed attempts, with ±20 % random jitter; null after the last.</summary>
    public static TimeSpan? Delay(int failedAttempts)
    {
        if (failedAttempts < 1 || failedAttempts > Backoff.Count)
        {
            return null;
        }
        var jitter = 0.8 + (RandomNumberGenerator.GetInt32(0, 401) / 1000.0);
        return TimeSpan.FromMilliseconds(Backoff[failedAttempts - 1].TotalMilliseconds * jitter);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        do
        {
            try
            {
                while (await RunOnceAsync(stoppingToken) == Batch)
                {
                    // A full batch: there may be more waiting.
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.WebhookDispatcherFailed(logger, e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Sends the deliveries that are due now. Returns how many were attempted: none in isolated mode, where they wait.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        if (suite.Isolated)
        {
            return 0;
        }
        var now = time.GetUtcNow().UtcDateTime;
        List<WebhookDelivery> due;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            due = await db.WebhookDeliveries.AsNoTracking().Include(d => d.Endpoint)
                .Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptUtc <= now)
                .OrderBy(d => d.NextAttemptUtc).ThenBy(d => d.Id).Take(Batch).ToListAsync(ct);
        }

        var protector = protection.CreateProtector(ProtectorPurpose);
        foreach (var delivery in due)
        {
            await AttemptAsync(delivery, protector, ct);
        }
        return due.Count;
    }

    private async Task AttemptAsync(WebhookDelivery delivery, IDataProtector protector, CancellationToken ct)
    {
        var endpoint = delivery.Endpoint;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Read again: an earlier delivery of this batch may have turned the endpoint off (410 Gone).
        if (!await db.WebhookEndpoints.AnyAsync(e => e.Id == delivery.EndpointId && e.IsEnabled, ct))
        {
            await db.WebhookDeliveries.Where(d => d.Id == delivery.Id && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeliveryStatus.Cancelled).SetProperty(d => d.NextAttemptUtc, (DateTime?)null), ct);
            return;
        }

        var attempts = delivery.Attempts + 1;
        var started = time.GetUtcNow();
        int? status = null;
        string? error = null;
        try
        {
            var key = WebhookSigner.KeyOf(protector.Unprotect(endpoint.ProtectedSecret));
            var body = Encoding.UTF8.GetBytes(delivery.Payload);
            var id = delivery.EventId.ToString();
            var timestamp = started.ToUnixTimeSeconds();
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Url) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(CloudEvent.ContentType);
            request.Headers.TryAddWithoutValidation("webhook-id", id);
            request.Headers.TryAddWithoutValidation("webhook-timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("webhook-signature", WebhookSigner.Sign(key, id, timestamp, body));
            request.Headers.UserAgent.ParseAdd("handover-log-webhooks/1");

            using var client = clients.CreateClient(ClientName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var watch = Stopwatch.StartNew();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            status = (int)response.StatusCode;
            error = $"{watch.ElapsedMilliseconds} ms";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            error = "Timed out after 10 seconds.";
        }
        catch (HttpRequestException e)
        {
            error = e.Message;
        }
        catch (CryptographicException)
        {
            // The data protection keys changed: the secret cannot be read, so nothing can be signed.
            error = "The signing secret cannot be read. Create a new secret for the endpoint.";
        }

        var now = time.GetUtcNow().UtcDateTime;
        DeliveryStatus next;
        DateTime? nextAttempt = null;
        if (status is >= 200 and < 300)
        {
            next = DeliveryStatus.Delivered;
        }
        else if (status is null or >= 500)
        {
            var wait = Delay(attempts);
            next = wait is null ? DeliveryStatus.Failed : DeliveryStatus.Pending;
            nextAttempt = wait is null ? null : now + wait.Value;
        }
        else
        {
            next = DeliveryStatus.Failed;
        }
        if (next == DeliveryStatus.Failed && (status is null or >= 500))
        {
            Log.WebhookGaveUp(logger, delivery.Id, endpoint.Id, attempts);
        }
        else if (next != DeliveryStatus.Delivered)
        {
            Log.WebhookFailed(logger, delivery.Id, endpoint.Id, attempts, status);
        }

        error = error is { Length: > 300 } ? error[..300] : error;
        // Only while it still waits: an administrator may have cancelled it during the attempt.
        await db.WebhookDeliveries.Where(d => d.Id == delivery.Id && d.Status == DeliveryStatus.Pending).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.Status, next)
            .SetProperty(d => d.Attempts, attempts)
            .SetProperty(d => d.LastAttemptUtc, now)
            .SetProperty(d => d.NextAttemptUtc, nextAttempt)
            .SetProperty(d => d.LastStatusCode, status)
            .SetProperty(d => d.LastError, error), ct);

        if (status == 410)
        {
            await db.WebhookEndpoints.Where(e => e.Id == endpoint.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.IsEnabled, false), ct);
            await db.WebhookDeliveries.Where(d => d.EndpointId == endpoint.Id && d.Status == DeliveryStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeliveryStatus.Cancelled).SetProperty(d => d.NextAttemptUtc, (DateTime?)null), ct);
            Log.WebhookGone(logger, endpoint.Id);
        }
    }
}
