namespace HandoverLog.Domain;

/// <summary>
/// One entry of the audit trail: who did what and when. The database refuses changes to entries (triggers); they are
/// removed only by the retention period of the settings and with the demo data they describe.
/// </summary>
public sealed class AuditEntry
{
    public const int DetailMaxLength = 2000;

    public long Id { get; set; }

    public DateTime Utc { get; set; }

    /// <summary>The person, or null for an integration or the application itself.</summary>
    public int? ActorId { get; set; }

    /// <summary>The person's name at the time, "API key: …" for an integration, or "System".</summary>
    public required string ActorName { get; set; }

    /// <summary>What happened, such as "handover.acknowledged" (see <see cref="AuditActions"/>).</summary>
    public required string Action { get; set; }

    /// <summary>The handover the entry is about, if any. Not a foreign key: the trail outlives the record.</summary>
    public int? HandoverId { get; set; }

    /// <summary>What the entry is about, such as "followup:12" or "team:3".</summary>
    public string? Target { get; set; }

    /// <summary>Details, such as the changed fields or the reason of an amendment.</summary>
    public string? Detail { get; set; }

    public bool IsDemo { get; set; }
}

public static class AuditActions
{
    public const string HandoverCreated = "handover.created";
    public const string HandoverUpdated = "handover.updated";
    public const string HandoverSubmitted = "handover.submitted";
    public const string HandoverAcknowledged = "handover.acknowledged";
    public const string HandoverAmended = "handover.amended";
    public const string AmendmentAcknowledged = "amendment.acknowledged";
    public const string HandoverDeleted = "handover.deleted";
    public const string FollowUpCompleted = "followup.completed";
    public const string FollowUpCancelled = "followup.cancelled";
    public const string FollowUpReopened = "followup.reopened";
    public const string FollowUpReassigned = "followup.reassigned";
    public const string TeamSaved = "team.saved";
    public const string TemplateSaved = "template.saved";
    public const string UserSaved = "user.saved";
    public const string UserDeleted = "user.deleted";
    public const string SettingsSaved = "settings.saved";
    public const string ApiKeyCreated = "apikey.created";
    public const string ApiKeyRevoked = "apikey.revoked";
    public const string WebhookSaved = "webhook.saved";
    public const string WebhookDeleted = "webhook.deleted";
    public const string RetentionDeleted = "retention.deleted";
    public const string DataImported = "data.imported";
    public const string EquipmentReported = "equipment.reported";
    public const string FollowUpSentAsTask = "followup.sent_as_task";

    public static readonly IReadOnlyList<string> All =
    [
        HandoverCreated, HandoverUpdated, HandoverSubmitted, HandoverAcknowledged, HandoverAmended, AmendmentAcknowledged, HandoverDeleted,
        FollowUpCompleted, FollowUpCancelled, FollowUpReopened, FollowUpReassigned, TeamSaved, TemplateSaved, UserSaved, UserDeleted,
        SettingsSaved, ApiKeyCreated, ApiKeyRevoked, WebhookSaved, WebhookDeleted, RetentionDeleted, DataImported, EquipmentReported,
        FollowUpSentAsTask,
    ];
}

/// <summary>Organisation-wide settings, stored as a single row.</summary>
public sealed class Settings
{
    public int Id { get; set; } = 1;

    public string OrganizationName { get; set; } = "";

    /// <summary>IANA time zone of the organisation, for example Europe/Helsinki. Teams may have their own.</summary>
    public string TimeZoneId { get; set; } = "Europe/Helsinki";

    /// <summary>Days after the end of the shift that handovers are kept; then they are deleted with their follow-ups.</summary>
    public int HandoverRetentionDays { get; set; } = 730;

    /// <summary>Days that audit trail entries are kept.</summary>
    public int AuditRetentionDays { get; set; } = 1095;

    /// <summary>
    /// This installation's id, the source of its webhook events (<c>urn:jsp-it:handover-log:&lt;id&gt;</c>). Created at the
    /// first start; not exported.
    /// </summary>
    public string InstallationId { get; set; } = "";

    /// <summary>The export id of the last import from another JSP-IT Business Suite installation, or null.</summary>
    public string? LastImportId { get; set; }
}

[Flags]
public enum ApiScopes
{
    None = 0,

    /// <summary>Read teams, templates, handovers, follow-ups and the calendar.</summary>
    Read = 1,

    /// <summary>Create handovers and complete follow-ups.</summary>
    Write = 2,
}

/// <summary>
/// A key for an integration, such as a checklist or calendar app, to use the versioned API. Only its SHA-256 hash is
/// stored; the key itself is shown once when it is created.
/// </summary>
public sealed class ApiKey
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>The start of the key, to recognise it in the list ("hlk_AbC1…").</summary>
    public required string Prefix { get; set; }

    /// <summary>SHA-256 of the key, hex.</summary>
    public required string Hash { get; set; }

    public ApiScopes Scopes { get; set; } = ApiScopes.Read;

    public DateTime CreatedUtc { get; set; }

    public DateTime? LastUsedUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    public bool IsActive => RevokedUtc is null;
}

/// <summary>An address that receives webhook events (CloudEvents in the Standard Webhooks envelope).</summary>
public sealed class WebhookEndpoint
{
    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public required string Url { get; set; }

    public string? Description { get; set; }

    /// <summary>The signing secret ("whsec_…"), protected with the application's data protection keys.</summary>
    public required string ProtectedSecret { get; set; }

    /// <summary>The event types it receives, comma-separated, or "*" for all.</summary>
    public string EventTypes { get; set; } = "*";

    public bool IsEnabled { get; set; } = true;

    public DateTime CreatedUtc { get; set; }

    public List<WebhookDelivery> Deliveries { get; set; } = [];

    public bool Wants(string eventType) =>
        EventTypes == "*" || EventTypes.Split(',', StringSplitOptions.TrimEntries).Contains(eventType, StringComparer.Ordinal);
}

public enum DeliveryStatus
{
    Pending = 0,
    Delivered = 1,
    Failed = 2,
    Cancelled = 3,
}

/// <summary>One event for one endpoint, with its attempts. Kept for 30 days as the delivery log.</summary>
public sealed class WebhookDelivery
{
    public long Id { get; set; }

    public int EndpointId { get; set; }

    public WebhookEndpoint Endpoint { get; set; } = null!;

    /// <summary>The CloudEvents id, also sent as <c>webhook-id</c> on every attempt.</summary>
    public Guid EventId { get; set; }

    public required string EventType { get; set; }

    /// <summary>The event as sent: the CloudEvents JSON.</summary>
    public required string Payload { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DeliveryStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTime? NextAttemptUtc { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public int? LastStatusCode { get; set; }

    public string? LastError { get; set; }
}

/// <summary>The answer to an API request with an <c>Idempotency-Key</c>, kept for 24 hours to answer a retry the same way.</summary>
public sealed class IdempotencyRecord
{
    public long Id { get; set; }

    /// <summary>Who made the request: "key:3" for an API key, "user:5" for a person.</summary>
    public required string Client { get; set; }

    public required string Key { get; set; }

    /// <summary>SHA-256 of the method, path and body: the same key with another request is refused.</summary>
    public required string RequestHash { get; set; }

    public int StatusCode { get; set; }

    public required string Response { get; set; }

    public DateTime CreatedUtc { get; set; }
}
