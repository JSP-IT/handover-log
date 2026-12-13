namespace HandoverLog.Domain;

/// <summary>
/// A follow-up sent as a task to another app of JSP-IT Business Suite, such as a one-off checklist in Business
/// Checklists or a task of an onboarding in Employee Onboarding: the link to the task there and its status, as the
/// other app last told it. One per follow-up and app: sending again to the same app gives the same task there (the
/// idempotency key) and updates this record. When the task is done there, the follow-up is marked done here once
/// (<see cref="DoneApplied"/>); a person who opens it again keeps it open.
/// </summary>
public sealed class FollowUpTask
{
    public const int AppMaxLength = 40;
    public const int AppNameMaxLength = 100;
    public const int TaskIdMaxLength = 80;
    public const int UrlMaxLength = 500;
    public const int TitleMaxLength = 200;
    public const int StatusMaxLength = 20;

    public const string Open = "open";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public int Id { get; set; }

    public int FollowUpId { get; set; }

    public FollowUp FollowUp { get; set; } = null!;

    /// <summary>The other app's id, such as "business-checklists".</summary>
    public required string App { get; set; }

    /// <summary>The other app's display name, such as "Business Checklists".</summary>
    public required string AppName { get; set; }

    /// <summary>The task's id in the other app, such as "checklist-981".</summary>
    public required string TaskId { get; set; }

    /// <summary>The task's page in the other app (an http or https address), or null when it gave none.</summary>
    public string? TaskUrl { get; set; }

    /// <summary>The task's title in the other app.</summary>
    public required string Title { get; set; }

    public DateTime SentUtc { get; set; }

    /// <summary>The person who sent it; null when that user was deleted later.</summary>
    public int? SentById { get; set; }

    public User? SentBy { get; set; }

    /// <summary>"open", "done" or "cancelled" as the other app last told it, or null before the first answer.</summary>
    public string? Status { get; set; }

    /// <summary>When the task was done in the other app (only when <see cref="Status"/> is "done").</summary>
    public DateTime? DoneUtc { get; set; }

    /// <summary>When the other app was last asked about the task; it is asked at most once a minute.</summary>
    public DateTime? StatusCheckedUtc { get; set; }

    /// <summary>The task being done has already marked the follow-up done (once).</summary>
    public bool DoneApplied { get; set; }

    /// <summary>The status may still change: neither done nor cancelled.</summary>
    public bool IsPending => Status is not (Done or Cancelled);
}
