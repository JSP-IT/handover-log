namespace HandoverLog.Domain;

/// <summary>A team that hands over work between shifts or between people, such as a reception or a warehouse.</summary>
public sealed class Team
{
    public int Id { get; set; }

    /// <summary>The team's id in the API and in webhook events; never changes.</summary>
    public Guid Uid { get; set; } = Guid.NewGuid();

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>IANA time zone of the team, or null for the organisation's time zone.</summary>
    public string? TimeZoneId { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }

    public List<TeamMember> Members { get; set; } = [];

    public List<WorkArea> WorkAreas { get; set; } = [];
}

/// <summary>A person's membership in a team: members see, write and acknowledge the team's handovers.</summary>
public sealed class TeamMember
{
    public int TeamId { get; set; }

    public Team Team { get; set; } = null!;

    public int UserId { get; set; }

    public User User { get; set; } = null!;
}

/// <summary>A part of a team's responsibility, such as "Front desk" or "Cold storage". Optional on a handover.</summary>
public sealed class WorkArea
{
    public int Id { get; set; }

    public Guid Uid { get; set; } = Guid.NewGuid();

    public int TeamId { get; set; }

    public Team Team { get; set; } = null!;

    public required string Name { get; set; }

    public string? Description { get; set; }

    public bool IsActive { get; set; } = true;

    public bool IsDemo { get; set; }
}
