using System.Security.Cryptography;
using System.Text;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Integration;

/// <summary>An endpoint with the numbers of its recent deliveries, for the administration page.</summary>
public sealed record EndpointSummary(WebhookEndpoint Endpoint, int Pending, int Failed, DateTime? LastDeliveredUtc);

/// <summary>
/// The administrators' integration settings: API keys for the versioned API, and webhook endpoints with their
/// delivery log. Keys and secrets are shown once when they are created; only a hash of a key and the protected secret
/// are stored. Every change writes the audit trail, without the key or the secret.
/// </summary>
public sealed class IntegrationService(
    IDbContextFactory<HandoverDbContext> dbFactory,
    SettingsService settings,
    IDataProtectionProvider protection,
    OutboundGuard guard,
    SuiteSettings suite)
{
    public const string KeyPrefix = "hlk_";

    /// <summary>The SHA-256 of a key, in lower-case hex, as stored.</summary>
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public async Task<List<ApiKey>> KeysAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ApiKeys.AsNoTracking().OrderBy(k => k.RevokedUtc != null).ThenBy(k => k.Name).ThenBy(k => k.Id).ToListAsync(ct);
    }

    /// <summary>Creates a key; returns it with the key itself, which is shown only now.</summary>
    public async Task<(ApiKey Key, string Secret)> CreateKeyAsync(Actor actor, string name, ApiScopes scopes, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var cleanName = HandoverService.Required(name, 100, "name");
        if (scopes is not (ApiScopes.Read or (ApiScopes.Read | ApiScopes.Write)))
        {
            throw new HandoverException("scopes");
        }
        var secret = KeyPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = settings.Clock.UtcNow;
        var key = new ApiKey { Name = cleanName, Prefix = secret[..12], Hash = Hash(secret), Scopes = scopes, CreatedUtc = now };
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, now, AuditActions.ApiKeyCreated, target: $"apikey:{key.Id}", detail: $"{cleanName} ({ScopeText(scopes)})");
        await db.SaveChangesAsync(ct);
        return (key, secret);
    }

    public async Task RevokeKeyAsync(Actor actor, int id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Id == id, ct) ?? throw new HandoverException("not_found");
        if (key.RevokedUtc is not null)
        {
            return;
        }
        var now = settings.Clock.UtcNow;
        key.RevokedUtc = now;
        Audit.Add(db, actor, now, AuditActions.ApiKeyRevoked, target: $"apikey:{key.Id}", detail: key.Name);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<EndpointSummary>> EndpointsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var endpoints = await db.WebhookEndpoints.AsNoTracking().OrderBy(e => e.Url).ThenBy(e => e.Id).ToListAsync(ct);
        var counts = await db.WebhookDeliveries.GroupBy(d => d.EndpointId)
            .Select(g => new
            {
                g.Key,
                Pending = g.Count(d => d.Status == DeliveryStatus.Pending),
                Failed = g.Count(d => d.Status == DeliveryStatus.Failed),
                Last = g.Where(d => d.Status == DeliveryStatus.Delivered).Max(d => d.LastAttemptUtc),
            })
            .ToDictionaryAsync(x => x.Key, ct);
        return [.. endpoints.Select(e => counts.TryGetValue(e.Id, out var c)
            ? new EndpointSummary(e, c.Pending, c.Failed, c.Last)
            : new EndpointSummary(e, 0, 0, null))];
    }

    /// <summary>Adds an endpoint; returns it with its signing secret, which is shown only now.</summary>
    public async Task<(WebhookEndpoint Endpoint, string Secret)> CreateEndpointAsync(Actor actor, string url, string? description,
        IReadOnlyCollection<string> eventTypes, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        var secret = WebhookSigner.NewSecret();
        var endpoint = new WebhookEndpoint
        {
            Url = CheckUrl(url),
            Description = HandoverService.Optional(description, 200, "too_long"),
            EventTypes = CheckEventTypes(eventTypes),
            ProtectedSecret = Protector().Protect(secret),
            CreatedUtc = settings.Clock.UtcNow,
        };
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.WebhookEndpoints.Add(endpoint);
        await db.SaveChangesAsync(ct);
        Audit.Add(db, actor, endpoint.CreatedUtc, AuditActions.WebhookSaved, target: $"webhook:{endpoint.Id}", detail: $"{AuditUrl(endpoint.Url)} ({endpoint.EventTypes})");
        await db.SaveChangesAsync(ct);
        return (endpoint, secret);
    }

    /// <summary>Changes an endpoint's address, description, event types or whether it is on. Turning it off cancels what waits.</summary>
    public async Task UpdateEndpointAsync(Actor actor, int id, string url, string? description, IReadOnlyCollection<string> eventTypes, bool enabled,
        CancellationToken ct = default)
    {
        RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var endpoint = await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new HandoverException("not_found");
        endpoint.Url = CheckUrl(url);
        endpoint.Description = HandoverService.Optional(description, 200, "too_long");
        endpoint.EventTypes = CheckEventTypes(eventTypes);
        endpoint.IsEnabled = enabled;
        var now = settings.Clock.UtcNow;
        Audit.Add(db, actor, now, AuditActions.WebhookSaved, target: $"webhook:{endpoint.Id}",
            detail: $"{AuditUrl(endpoint.Url)} ({endpoint.EventTypes}){(enabled ? "" : ", off")}");
        await db.SaveChangesAsync(ct);
        if (!enabled)
        {
            await CancelPendingAsync(db, id, ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>Replaces the signing secret; returns the new one, which is shown only now.</summary>
    public async Task<string> RotateSecretAsync(Actor actor, int id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var endpoint = await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new HandoverException("not_found");
        var secret = WebhookSigner.NewSecret();
        endpoint.ProtectedSecret = Protector().Protect(secret);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.WebhookSaved, target: $"webhook:{endpoint.Id}", detail: "new secret");
        await db.SaveChangesAsync(ct);
        return secret;
    }

    public async Task DeleteEndpointAsync(Actor actor, int id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var endpoint = await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new HandoverException("not_found");
        db.WebhookEndpoints.Remove(endpoint);
        Audit.Add(db, actor, settings.Clock.UtcNow, AuditActions.WebhookDeleted, target: $"webhook:{endpoint.Id}", detail: AuditUrl(endpoint.Url));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The address of an endpoint as the audit trail keeps it: only its host, because a path or query may carry a token.</summary>
    internal static string AuditUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) + (uri.PathAndQuery.Length > 1 ? "/…" : "") : "?";

    /// <summary>Queues a <c>webhook.test.v1</c> event for an enabled endpoint, whatever event types it receives.</summary>
    public async Task SendTestAsync(Actor actor, int id, CancellationToken ct = default)
    {
        RequireAdmin(actor);
        if (suite.Isolated)
        {
            throw new HandoverException("webhook_isolated");
        }
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var endpoint = await db.WebhookEndpoints.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new HandoverException("not_found");
        if (!endpoint.IsEnabled)
        {
            throw new HandoverException("webhook_off");
        }
        var now = settings.Clock.UtcNow;
        var eventId = Guid.NewGuid();
        var data = new { endpoint = endpoint.Uid, message = "A test event from Handover Log." };
        var payload = CloudEvent.Create(eventId, settings.Current.Settings.InstallationId, EventTypes.Test, now, endpoint.Uid.ToString(), data).ToJson();
        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            EndpointId = endpoint.Id,
            EventId = eventId,
            EventType = EventTypes.Test,
            Payload = payload,
            CreatedUtc = now,
            Status = DeliveryStatus.Pending,
            NextAttemptUtc = now,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The latest deliveries of an endpoint, newest first.</summary>
    public async Task<List<WebhookDelivery>> DeliveriesAsync(int endpointId, int max = 50, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.WebhookDeliveries.AsNoTracking().Where(d => d.EndpointId == endpointId)
            .OrderByDescending(d => d.CreatedUtc).ThenByDescending(d => d.Id).Take(Math.Clamp(max, 1, 500)).ToListAsync(ct);
    }

    public static string ScopeText(ApiScopes scopes) => scopes.HasFlag(ApiScopes.Write) ? "read, write" : "read";

    private IDataProtector Protector() => protection.CreateProtector(WebhookDispatcher.ProtectorPurpose);

    private string CheckUrl(string? url)
    {
        var clean = url?.Trim();
        return guard.IsAllowedUrl(clean) ? clean! : throw new HandoverException("webhook_url");
    }

    private static string CheckEventTypes(IReadOnlyCollection<string> eventTypes)
    {
        ArgumentNullException.ThrowIfNull(eventTypes);
        if (eventTypes.Contains("*"))
        {
            return "*";
        }
        var chosen = EventTypes.All.Where(eventTypes.Contains).ToList();
        if (chosen.Count == 0 || chosen.Count != eventTypes.Distinct().Count())
        {
            throw new HandoverException("event_types");
        }
        return chosen.Count == EventTypes.All.Count ? "*" : string.Join(',', chosen);
    }

    private static async Task CancelPendingAsync(HandoverDbContext db, int endpointId, CancellationToken ct) =>
        await db.WebhookDeliveries.Where(d => d.EndpointId == endpointId && d.Status == DeliveryStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeliveryStatus.Cancelled).SetProperty(d => d.NextAttemptUtc, (DateTime?)null), ct);

    private static void RequireAdmin(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.IsAdmin)
        {
            throw new HandoverException("forbidden");
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
