namespace HandoverLog.Domain;

/// <summary>The kind of a section of a handover.</summary>
public enum SectionKind
{
    /// <summary>Free text, such as "Situation" or "Customers waiting".</summary>
    Notes = 0,

    /// <summary>A list of items to tick, such as "Cash register counted".</summary>
    Checklist = 1,
}

/// <summary>A structured handover form: the sections a handover starts with.</summary>
public sealed class HandoverTemplate
{
    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>The team that uses the template, or null for every team.</summary>
    public int? TeamId { get; set; }

    public Team? Team { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public bool IsDemo { get; set; }

    public List<TemplateSection> Sections { get; set; } = [];
}

public sealed class TemplateSection
{
    public int Id { get; set; }

    public int TemplateId { get; set; }

    public int SortOrder { get; set; }

    public required string Title { get; set; }

    public SectionKind Kind { get; set; }

    /// <summary>A short hint shown under the section, such as "Who is still in the building?".</summary>
    public string? Guidance { get; set; }

    /// <summary>The checklist items, one per line (checklist sections only).</summary>
    public string? Items { get; set; }

    /// <summary>The section must be filled in (notes) or every item ticked or explained (checklist) before submitting.</summary>
    public bool Required { get; set; }

    public IReadOnlyList<string> ItemList => Checklist.Lines(Items);
}
