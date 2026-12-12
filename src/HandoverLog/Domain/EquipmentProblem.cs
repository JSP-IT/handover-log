namespace HandoverLog.Domain;

public enum EquipmentProblemKind
{
    /// <summary>The item is broken or does not work as it should.</summary>
    Broken = 0,

    /// <summary>The item is not where it should be.</summary>
    Missing = 1,
}

/// <summary>
/// A broken or missing item noted in a handover and reported to Equipment Checkout, an app of JSP-IT Business Suite.
/// The problem is stored here first and then reported there as the person who wrote it, so nothing is lost when
/// Equipment Checkout cannot be reached; it is linked once Equipment Checkout has the report. A problem is not part of
/// the handover's content (like a follow-up's progress, it is work done after the handover), so it can be reported also
/// on an acknowledged handover.
/// </summary>
public sealed class EquipmentProblem
{
    public const int NoteMaxLength = 1000;
    public const int RefMaxLength = 80;
    public const int UrlMaxLength = 500;
    public const int TagMaxLength = 40;
    public const int NameMaxLength = 200;
    public const int SourceTitleMaxLength = 200;
    public const int ErrorDetailMaxLength = 500;

    public int Id { get; set; }

    /// <summary>The problem's id; the report's idempotency key is made from it, so trying again never reports it twice.</summary>
    public Guid Uid { get; set; } = Guid.NewGuid();

    public int HandoverId { get; set; }

    public Handover Handover { get; set; } = null!;

    public EquipmentProblemKind Kind { get; set; }

    public string? Note { get; set; }

    /// <summary>The report asks Equipment Checkout to take the item out of use (maintenance).</summary>
    public bool TakeOutOfUse { get; set; }

    /// <summary>The item's id in Equipment Checkout.</summary>
    public required string ItemId { get; set; }

    public required string ItemTag { get; set; }

    public required string ItemName { get; set; }

    /// <summary>The item's page in Equipment Checkout, or null when it gave none.</summary>
    public string? ItemUrl { get; set; }

    /// <summary>The title of the handover sent with the report, kept so that a new try sends exactly the same report.</summary>
    public required string SourceTitle { get; set; }

    /// <summary>The report's id in Equipment Checkout, once it has the report.</summary>
    public string? ProblemRef { get; set; }

    /// <summary>The report on the item's page in Equipment Checkout, once it has the report.</summary>
    public string? ProblemUrl { get; set; }

    /// <summary>The item's status in Equipment Checkout after the report, such as "maintenance".</summary>
    public string? ItemStatus { get; set; }

    public int? ReportedById { get; set; }

    public User? ReportedBy { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>When Equipment Checkout took the report; null until then.</summary>
    public DateTime? LinkedUtc { get; set; }

    /// <summary>Why the last try did not reach Equipment Checkout (a message key such as "unavailable"), or null.</summary>
    public string? SendError { get; set; }

    /// <summary>Equipment Checkout's own explanation of a refusal, as plain text, or null.</summary>
    public string? SendErrorDetail { get; set; }

    public bool IsDemo { get; set; }

    public bool IsLinked => LinkedUtc is not null;
}
