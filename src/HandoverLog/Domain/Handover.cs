namespace HandoverLog.Domain;

public enum HandoverStatus
{
    /// <summary>Being written; only the author sees it.</summary>
    Draft = 0,

    /// <summary>Handed over and waiting for the next person to acknowledge it.</summary>
    Submitted = 1,

    /// <summary>Acknowledged: the record is locked, and changes are made only as amendments.</summary>
    Acknowledged = 2,
}

public enum Priority
{
    Normal = 0,
    High = 1,
    Urgent = 2,
}

/// <summary>
/// A shift or responsibility handover: what happened, what was done and what is still open, written by the person
/// handing over and acknowledged by the person taking over. Once acknowledged the record is locked: the database
/// refuses changes to its content (triggers), and corrections are added as <see cref="Amendment"/>s.
/// </summary>
public sealed class Handover
{
    public const int TitleMaxLength = 150;
    public const int SummaryMaxLength = 4000;
    public const int ShiftLabelMaxLength = 60;
    public const int NoteMaxLength = 1000;

    public int Id { get; set; }

    /// <summary>The handover's id in the API and in webhook events; never changes.</summary>
    public Guid Uid { get; set; } = Guid.NewGuid();

    public int TeamId { get; set; }

    public Team Team { get; set; } = null!;

    public int? WorkAreaId { get; set; }

    public WorkArea? WorkArea { get; set; }

    /// <summary>The template the handover was started from, if any. The sections are copies, so changing the template later changes nothing here.</summary>
    public int? TemplateId { get; set; }

    public HandoverTemplate? Template { get; set; }

    public required string Title { get; set; }

    /// <summary>A short name of the shift, such as "Morning shift" or "On-call week 12".</summary>
    public string? ShiftLabel { get; set; }

    /// <summary>Start of the shift or responsibility period that is handed over.</summary>
    public DateTime ShiftStartUtc { get; set; }

    /// <summary>End of the period: the time of the handover.</summary>
    public DateTime ShiftEndUtc { get; set; }

    public Priority Priority { get; set; }

    public HandoverStatus Status { get; set; }

    /// <summary>The overall situation in a few sentences.</summary>
    public string? Summary { get; set; }

    /// <summary>The person who hands over, or null when an integration created the handover (see <see cref="SourceName"/>).</summary>
    public int? AuthorId { get; set; }

    public User? Author { get; set; }

    /// <summary>For a handover from an integration: the API key's name or the other app's title.</summary>
    public string? SourceName { get; set; }

    /// <summary>For a handover from another app: the app's id, such as "business-checklists".</summary>
    public string? SourceApp { get; set; }

    /// <summary>For a handover from another app: the address of the record there.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>For a handover to one person (a responsibility handover): only they, or a supervisor, acknowledge it.</summary>
    public int? RecipientId { get; set; }

    public User? Recipient { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public DateTime? SubmittedUtc { get; set; }

    public DateTime? AcknowledgedUtc { get; set; }

    public int? AcknowledgedById { get; set; }

    public User? AcknowledgedBy { get; set; }

    public string? AcknowledgementNote { get; set; }

    /// <summary>Increases with every change; a save from an older version is refused (optimistic concurrency).</summary>
    public int Version { get; set; } = 1;

    /// <summary>The text of the handover, its sections, activities, follow-ups and amendments in lower case, for searching.</summary>
    public string SearchText { get; set; } = "";

    public bool IsDemo { get; set; }

    public List<HandoverSection> Sections { get; set; } = [];

    public List<HandoverActivity> Activities { get; set; } = [];

    public List<FollowUp> FollowUps { get; set; } = [];

    public List<Amendment> Amendments { get; set; } = [];

    public bool IsLocked => Status == HandoverStatus.Acknowledged;
}

/// <summary>A section of a handover, copied from the template: notes, or a checklist with ticked and unticked items.</summary>
public sealed class HandoverSection
{
    public int Id { get; set; }

    public int HandoverId { get; set; }

    public int SortOrder { get; set; }

    public required string Title { get; set; }

    public SectionKind Kind { get; set; }

    public string? Guidance { get; set; }

    public bool Required { get; set; }

    /// <summary>The notes (notes sections).</summary>
    public string? Text { get; set; }

    /// <summary>The checklist, one item per line as "[x] item" or "[ ] item" (checklist sections).</summary>
    public string? Checklist { get; set; }
}

/// <summary>An activity of the shift: done, or still outstanding for the next shift.</summary>
public sealed class HandoverActivity
{
    public int Id { get; set; }

    public int HandoverId { get; set; }

    public int SortOrder { get; set; }

    public required string Text { get; set; }

    public bool IsDone { get; set; }

    public string? Note { get; set; }
}

public enum FollowUpStatus
{
    Open = 0,
    Done = 1,
    Cancelled = 2,
}

/// <summary>
/// A follow-up responsibility from a handover: something that someone must do, with an optional person and due date.
/// Its progress (done, cancelled, reassigned) is tracked on its own, with an audit entry for every change, so it never
/// changes the acknowledged handover itself.
/// </summary>
public sealed class FollowUp
{
    public const int TitleMaxLength = 200;
    public const int DetailMaxLength = 2000;

    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public int HandoverId { get; set; }

    public Handover Handover { get; set; } = null!;

    public int SortOrder { get; set; }

    public required string Title { get; set; }

    public string? Detail { get; set; }

    public int? AssigneeId { get; set; }

    public User? Assignee { get; set; }

    /// <summary>The day by which it should be done, in the team's time zone.</summary>
    public DateOnly? DueDate { get; set; }

    public Priority Priority { get; set; }

    public FollowUpStatus Status { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public DateTime? CompletedUtc { get; set; }

    public int? CompletedById { get; set; }

    public User? CompletedBy { get; set; }

    public string? CompletionNote { get; set; }

    public int Version { get; set; } = 1;

    /// <summary>The tasks this follow-up was sent as in other apps of JSP-IT Business Suite: at most one per app.</summary>
    public List<FollowUpTask> Tasks { get; set; } = [];
}

/// <summary>
/// A documented correction or addition to a handover after it was acknowledged: who, when, why and what. Amendments
/// are never changed or removed; the person taking over acknowledges them too.
/// </summary>
public sealed class Amendment
{
    public const int ReasonMaxLength = 300;
    public const int TextMaxLength = 4000;

    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public int HandoverId { get; set; }

    public Handover Handover { get; set; } = null!;

    public int? AuthorId { get; set; }

    public User? Author { get; set; }

    public DateTime CreatedUtc { get; set; }

    public required string Reason { get; set; }

    public required string Text { get; set; }

    public DateTime? AcknowledgedUtc { get; set; }

    public int? AcknowledgedById { get; set; }

    public User? AcknowledgedBy { get; set; }
}

/// <summary>Reads and writes the checklist text of a section: one item per line, "[x] item" or "[ ] item".</summary>
public static class Checklist
{
    public sealed record Item(string Label, bool Checked);

    public static IReadOnlyList<string> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static List<Item> Parse(string? text) =>
        [.. Lines(text).Select(line => line.StartsWith("[x]", StringComparison.OrdinalIgnoreCase) ? new Item(line[3..].Trim(), true)
            : line.StartsWith("[ ]", StringComparison.Ordinal) ? new Item(line[3..].Trim(), false)
            : new Item(line, false))];

    public static string Write(IEnumerable<Item> items) =>
        string.Join('\n', items.Where(i => !string.IsNullOrWhiteSpace(i.Label)).Select(i => (i.Checked ? "[x] " : "[ ] ") + i.Label.Trim()));

    /// <summary>The checklist of a template's items, none ticked.</summary>
    public static string FromItems(string? items) => Write(Lines(items).Select(l => new Item(l, false)));
}
