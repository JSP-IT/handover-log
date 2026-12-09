using HandoverLog.Domain;

namespace HandoverLog.Handovers;

/// <summary>A handover as it is written or changed. Times are UTC; the pages convert from the team's local time.</summary>
public sealed class HandoverForm
{
    public const int MaxSections = 30;
    public const int MaxActivities = 100;
    public const int MaxFollowUps = 50;

    /// <summary>The longest shift or responsibility period.</summary>
    public static readonly TimeSpan MaxShift = TimeSpan.FromDays(31);

    public int TeamId { get; set; }

    public int? WorkAreaId { get; set; }

    public int? TemplateId { get; set; }

    public string Title { get; set; } = "";

    public string? ShiftLabel { get; set; }

    public DateTime ShiftStartUtc { get; set; }

    public DateTime ShiftEndUtc { get; set; }

    public Priority Priority { get; set; }

    public string? Summary { get; set; }

    public int? RecipientId { get; set; }

    public List<SectionForm> Sections { get; set; } = [];

    public List<ActivityForm> Activities { get; set; } = [];

    public List<FollowUpForm> FollowUps { get; set; } = [];

    /// <summary>For a handover from another app (API): the app's id, such as "business-checklists".</summary>
    public string? SourceApp { get; set; }

    /// <summary>For a handover from another app (API): the address of the record there.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>For a handover from another app (API): the title of the record there.</summary>
    public string? SourceTitle { get; set; }
}

public sealed class SectionForm
{
    public string Title { get; set; } = "";

    public SectionKind Kind { get; set; }

    public string? Guidance { get; set; }

    public bool Required { get; set; }

    public string? Text { get; set; }

    public List<ChecklistItemForm> Items { get; set; } = [];
}

public sealed class ChecklistItemForm
{
    public string Label { get; set; } = "";

    public bool Checked { get; set; }
}

public sealed class ActivityForm
{
    public string Text { get; set; } = "";

    public bool IsDone { get; set; }

    public string? Note { get; set; }
}

public sealed class FollowUpForm
{
    /// <summary>The existing follow-up when a handover is changed, or null for a new one.</summary>
    public int? Id { get; set; }

    public string Title { get; set; } = "";

    public string? Detail { get; set; }

    public int? AssigneeId { get; set; }

    public DateOnly? DueDate { get; set; }

    public Priority Priority { get; set; }
}

/// <summary>The filters of the history, the reports and the API list.</summary>
public sealed record HistoryQuery
{
    public int? TeamId { get; init; }

    public int? WorkAreaId { get; init; }

    public HandoverStatus? Status { get; init; }

    public Priority? Priority { get; init; }

    /// <summary>The first day (in the organisation's time zone) on which the shift ended.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day (in the organisation's time zone) on which the shift ended.</summary>
    public DateOnly? To { get; init; }

    /// <summary>Words that must all appear in the handover's text, its sections, activities, follow-ups or amendments.</summary>
    public string? Text { get; init; }

    public int? AuthorId { get; init; }

    /// <summary>Only handovers that still have open follow-ups.</summary>
    public bool OpenFollowUps { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 25;
}

public sealed record FollowUpQuery
{
    public int? TeamId { get; init; }

    /// <summary>Only the follow-ups assigned to this person.</summary>
    public int? AssigneeId { get; init; }

    /// <summary>Only unassigned follow-ups.</summary>
    public bool Unassigned { get; init; }

    public FollowUpStatus? Status { get; init; } = FollowUpStatus.Open;

    /// <summary>Only the follow-ups due on or before this day.</summary>
    public DateOnly? DueBy { get; init; }

    public string? Text { get; init; }

    public int Max { get; init; } = 500;
}
