using System.Text.Json;
using System.Text.Json.Serialization;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Integration;

/// <summary>A CloudEvents 1.0 event in the structured JSON format.</summary>
public sealed record CloudEvent(
    [property: JsonPropertyName("specversion")] string SpecVersion,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("datacontenttype")] string DataContentType,
    [property: JsonPropertyName("data")] object Data)
{
    public const string ContentType = "application/cloudevents+json";

    /// <summary>The event source of this installation: <c>urn:jsp-it:handover-log:&lt;installation id&gt;</c>.</summary>
    public static string SourceOf(string installationId) => $"urn:jsp-it:handover-log:{installationId}";

    public static CloudEvent Create(Guid id, string installationId, string type, DateTime utc, string subject, object data) =>
        new("1.0", id.ToString(), SourceOf(installationId), type, Rfc3339(utc), subject, "application/json", data);

    /// <summary>UTC in RFC 3339 with milliseconds, such as 2026-12-07T06:00:00.000Z.</summary>
    public static string Rfc3339(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public string ToJson() => JsonSerializer.Serialize(this, Representations.Json);
}

/// <summary>
/// The transactional outbox: adds a pending delivery of the event for every enabled endpoint that wants it, in the
/// caller's unsaved changes, so that the event and the change are saved together. Demo data never sends events.
/// </summary>
public sealed class WebhookOutbox(SettingsService settings, SuiteSettings suite) : IEventOutbox
{
    public async Task AddAsync(HandoverDbContext db, string eventType, Handover handover, FollowUp? followUp, Amendment? amendment, DateTime now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(handover);
        // In isolated mode nothing waits for later: turning the mode off sends no backlog.
        if (handover.IsDemo || suite.Isolated)
        {
            return;
        }
        var endpoints = await db.WebhookEndpoints.Where(e => e.IsEnabled).ToListAsync(ct);
        var wanting = endpoints.Where(e => e.Wants(eventType)).ToList();
        if (wanting.Count == 0)
        {
            return;
        }

        var data = new EventData(
            Representations.Handover(handover, suite.PublicUrl),
            followUp is null ? null : Representations.FollowUp(followUp, handover),
            amendment is null ? null : Representations.Amendment(amendment));
        var subject = followUp is not null ? followUp.Uid : amendment is not null ? amendment.Uid : handover.Uid;
        var id = Guid.NewGuid();
        var payload = CloudEvent.Create(id, settings.Current.Settings.InstallationId, eventType, now, subject.ToString(), data).ToJson();
        foreach (var endpoint in wanting)
        {
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                EndpointId = endpoint.Id,
                EventId = id,
                EventType = eventType,
                Payload = payload,
                CreatedUtc = now,
                Status = DeliveryStatus.Pending,
                NextAttemptUtc = now,
            });
        }
    }
}
