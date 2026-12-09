using System.Text.Json;
using System.Text.Json.Serialization;
using HandoverLog.Domain;

namespace HandoverLog.Integration;

/// <summary>
/// The public representations of the integration API and the webhook events. Ids are the stable UUIDs, times are UTC
/// (RFC 3339), enumerations are lower-case strings. They carry no names, email addresses or notes of people: an
/// integration that needs more reads the handover through the API with its own key.
/// </summary>
public static class Representations
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Name(Priority priority) => priority.ToString().ToLowerInvariant();

    public static string Name(HandoverStatus status) => status.ToString().ToLowerInvariant();

    public static string Name(FollowUpStatus status) => status.ToString().ToLowerInvariant();

    public static NamedRef Team(Team team)
    {
        ArgumentNullException.ThrowIfNull(team);
        return new(team.Uid, team.Name);
    }

    public static NamedRef? WorkArea(WorkArea? area) => area is null ? null : new(area.Uid, area.Name);

    /// <summary>A handover without its content. The team and work area must be loaded.</summary>
    public static HandoverRef Handover(Handover handover, string publicUrl)
    {
        ArgumentNullException.ThrowIfNull(handover);
        return new(handover.Uid, Team(handover.Team), WorkArea(handover.WorkArea), handover.Title, handover.ShiftLabel,
            handover.ShiftStartUtc, handover.ShiftEndUtc, Name(handover.Priority), Name(handover.Status), handover.SubmittedUtc,
            handover.AcknowledgedUtc, handover.Version, Link(publicUrl, handover));
    }

    public static FollowUpRef FollowUp(FollowUp followUp, Handover handover)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(handover);
        return new(followUp.Uid, handover.Uid, followUp.Title, Name(followUp.Priority), Name(followUp.Status), followUp.DueDate,
            followUp.AssigneeId is not null, followUp.CompletedUtc, followUp.Version);
    }

    public static AmendmentRef Amendment(Amendment amendment)
    {
        ArgumentNullException.ThrowIfNull(amendment);
        return new(amendment.Uid, amendment.CreatedUtc, amendment.AcknowledgedUtc is not null, amendment.AcknowledgedUtc);
    }

    /// <summary>The handover's page in the application, or null when the public address is not configured.</summary>
    public static string? Link(string publicUrl, Handover handover)
    {
        ArgumentNullException.ThrowIfNull(handover);
        return string.IsNullOrEmpty(publicUrl) ? null : $"{publicUrl.TrimEnd('/')}/handovers/{handover.Id}";
    }
}

public sealed record NamedRef(Guid Id, string Name);

public sealed record HandoverRef(
    Guid Id,
    NamedRef Team,
    NamedRef? WorkArea,
    string Title,
    string? ShiftLabel,
    DateTime ShiftStart,
    DateTime ShiftEnd,
    string Priority,
    string Status,
    DateTime? SubmittedAt,
    DateTime? AcknowledgedAt,
    int Version,
    string? Url);

public sealed record FollowUpRef(
    Guid Id,
    Guid HandoverId,
    string Title,
    string Priority,
    string Status,
    DateOnly? DueDate,
    bool Assigned,
    DateTime? CompletedAt,
    int Version);

public sealed record AmendmentRef(Guid Id, DateTime CreatedAt, bool Acknowledged, DateTime? AcknowledgedAt);

/// <summary>The <c>data</c> of a webhook event.</summary>
public sealed record EventData(HandoverRef Handover, FollowUpRef? FollowUp, AmendmentRef? Amendment);
