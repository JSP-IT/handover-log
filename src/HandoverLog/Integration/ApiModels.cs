using System.Text.Json.Serialization;
using HandoverLog.Domain;

namespace HandoverLog.Integration;

/// <summary>An error of the API: a stable code that is never translated, and a message in the language of Accept-Language.</summary>
public sealed record ApiError(
    string Error,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null);

/// <summary>A page of a list: the items, and the cursor of the next page or null on the last page.</summary>
public sealed record ApiList<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record ApiWorkArea(Guid Id, string Name, bool Active);

public sealed record ApiTeam(Guid Id, string Name, string? Description, string TimeZone, bool Active, IReadOnlyList<ApiWorkArea> WorkAreas);

public sealed record ApiTemplateSection(string Title, string Kind, string? Guidance, bool Required, IReadOnlyList<string> Items);

public sealed record ApiTemplate(Guid Id, string Name, string? Description, NamedRef? Team, IReadOnlyList<ApiTemplateSection> Sections);

public sealed record ApiChecklistItem(string Label, bool Checked);

public sealed record ApiSection(string Title, string Kind, bool Required, string? Text, IReadOnlyList<ApiChecklistItem> Items);

public sealed record ApiActivity(string Text, bool Done, string? Note);

public sealed record ApiAmendment(Guid Id, DateTime CreatedAt, string Reason, string Text, bool Acknowledged, DateTime? AcknowledgedAt);

/// <summary>Where a handover came from, when another app created it.</summary>
public sealed record ApiSource(string? App, string? Title, string? Url);

/// <summary>
/// A handover with its content. Like the other representations it names no people: whether there is a recipient or an
/// acknowledgement is visible, not who.
/// </summary>
public sealed record ApiHandover(
    Guid Id,
    NamedRef Team,
    NamedRef? WorkArea,
    string Title,
    string? ShiftLabel,
    DateTime ShiftStart,
    DateTime ShiftEnd,
    string Priority,
    string Status,
    string? Summary,
    DateTime CreatedAt,
    DateTime? SubmittedAt,
    DateTime? AcknowledgedAt,
    int Version,
    ApiSource? Source,
    IReadOnlyList<ApiSection> Sections,
    IReadOnlyList<ApiActivity> Activities,
    IReadOnlyList<FollowUpRef> FollowUps,
    IReadOnlyList<ApiAmendment> Amendments,
    string? Url);

/// <summary>
/// One entry of the calendar feed for business calendars: a handed-over shift (<c>shift</c>, with its start and end)
/// or the due day of an open follow-up (<c>followup_due</c>, with its date).
/// </summary>
public sealed record ApiCalendarItem(
    string Id,
    string Kind,
    string Title,
    NamedRef Team,
    DateTime? Start,
    DateTime? End,
    DateOnly? Date,
    string Status,
    string Priority,
    Guid HandoverId,
    string? Url);

/// <summary>The body of <c>POST /api/v1/handovers</c>. Unknown fields are ignored.</summary>
public sealed record ApiHandoverInput(
    Guid? Team,
    Guid? WorkArea,
    Guid? Template,
    string? Title,
    string? ShiftLabel,
    DateTimeOffset? ShiftStart,
    DateTimeOffset? ShiftEnd,
    string? Priority,
    string? Summary,
    List<ApiSectionInput>? Sections,
    List<ApiActivity>? Activities,
    List<ApiFollowUpInput>? FollowUps,
    ApiSource? Source);

public sealed record ApiSectionInput(string? Title, string? Kind, string? Text, List<ApiChecklistItem>? Items);

public sealed record ApiFollowUpInput(string? Title, string? Detail, DateOnly? DueDate, string? Priority);

/// <summary>The body of <c>POST /api/v1/follow-ups/{id}/complete</c>.</summary>
public sealed record ApiCompleteInput(string? Note);

public static class ApiNames
{
    public static string Kind(SectionKind kind) => kind == SectionKind.Checklist ? "checklist" : "notes";

    public static SectionKind? ParseKind(string? kind) => kind switch
    {
        null or "notes" => SectionKind.Notes,
        "checklist" => SectionKind.Checklist,
        _ => null,
    };

    public static Priority? ParsePriority(string? priority) => priority switch
    {
        null or "normal" => Priority.Normal,
        "high" => Priority.High,
        "urgent" => Priority.Urgent,
        _ => null,
    };

    public static HandoverStatus? ParseStatus(string? status) => status switch
    {
        "draft" => HandoverStatus.Draft,
        "submitted" => HandoverStatus.Submitted,
        "acknowledged" => HandoverStatus.Acknowledged,
        _ => null,
    };

    public static FollowUpStatus? ParseFollowUpStatus(string? status) => status switch
    {
        "open" => FollowUpStatus.Open,
        "done" => FollowUpStatus.Done,
        "cancelled" => FollowUpStatus.Cancelled,
        _ => null,
    };
}
