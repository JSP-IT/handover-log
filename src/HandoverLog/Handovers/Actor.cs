using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>
/// Who does something: a signed-in person, or an integration with an API key (no user, sees every team, and cannot
/// acknowledge, because acknowledging is a person's statement).
/// </summary>
public sealed record Actor(int? UserId, UserRole Role, string Name)
{
    public bool IsPerson => UserId is not null;

    public bool SeesAllTeams => Role >= UserRole.Supervisor;

    public bool IsAdmin => IsPerson && Role == UserRole.Admin;

    public bool IsSupervisor => Role >= UserRole.Supervisor;

    public static Actor For(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new(user.Id, user.Role, user.Name);
    }

    /// <summary>An integration with an API key: it reads every team and writes as itself.</summary>
    public static Actor Integration(string name) => new(null, UserRole.Supervisor, name);

    /// <summary>The application itself, such as the retention job.</summary>
    public static readonly Actor System = new(null, UserRole.Admin, "System");
}

/// <summary>A refused action. Each key has a translation "error.{key}".</summary>
public sealed class HandoverException(string key, string? detail = null) : Exception($"Refused: {key}")
{
    public string Key { get; } = key;

    public string? Detail { get; } = detail;
}

/// <summary>Who may see and do what. The services check these on the server for every action.</summary>
public static class Access
{
    /// <summary>The teams whose handovers the actor sees, or null for every team.</summary>
    public static async Task<HashSet<int>?> VisibleTeamsAsync(HandoverDbContext db, Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.SeesAllTeams)
        {
            return null;
        }
        var teams = await db.TeamMembers.Where(m => m.UserId == actor.UserId).Select(m => m.TeamId).ToListAsync(ct);
        return [.. teams];
    }

    public static async Task<bool> IsMemberAsync(HandoverDbContext db, int teamId, int? userId, CancellationToken ct) =>
        userId is not null && await db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == userId, ct);

    /// <summary>The handovers the actor sees: of their teams (supervisors: every team), and drafts only their own.</summary>
    public static IQueryable<Handover> Visible(IQueryable<Handover> handovers, Actor actor, HashSet<int>? teams)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var visible = teams is null ? handovers : handovers.Where(h => teams.Contains(h.TeamId));
        var userId = actor.UserId;
        return visible.Where(h => h.Status != HandoverStatus.Draft || (userId != null && h.AuthorId == userId));
    }

    public static bool CanSee(Handover handover, Actor actor, HashSet<int>? teams)
    {
        ArgumentNullException.ThrowIfNull(handover);
        ArgumentNullException.ThrowIfNull(actor);
        return (teams is null || teams.Contains(handover.TeamId))
            && (handover.Status != HandoverStatus.Draft || (actor.UserId is not null && handover.AuthorId == actor.UserId));
    }

    /// <summary>The author changes a draft or a handover that has not been acknowledged yet.</summary>
    public static bool CanEdit(Handover handover, Actor actor) =>
        handover.Status != HandoverStatus.Acknowledged && actor.UserId is not null && handover.AuthorId == actor.UserId;

    /// <summary>
    /// A person other than the author acknowledges a submitted handover: the recipient if there is one, otherwise a
    /// member of the team; supervisors and administrators may acknowledge any.
    /// </summary>
    public static bool CanAcknowledge(Handover handover, Actor actor, bool isMember)
    {
        ArgumentNullException.ThrowIfNull(handover);
        ArgumentNullException.ThrowIfNull(actor);
        if (handover.Status != HandoverStatus.Submitted || !actor.IsPerson || handover.AuthorId == actor.UserId)
        {
            return false;
        }
        if (actor.IsSupervisor)
        {
            return true;
        }
        return handover.RecipientId is { } recipient ? recipient == actor.UserId : isMember;
    }

    /// <summary>The author, a supervisor or an administrator amends an acknowledged handover.</summary>
    public static bool CanAmend(Handover handover, Actor actor) =>
        handover.Status == HandoverStatus.Acknowledged && actor.IsPerson && (handover.AuthorId == actor.UserId || actor.IsSupervisor);

    /// <summary>An amendment is acknowledged like the handover, by someone other than its author.</summary>
    public static bool CanAcknowledgeAmendment(Handover handover, Amendment amendment, Actor actor, bool isMember)
    {
        ArgumentNullException.ThrowIfNull(handover);
        ArgumentNullException.ThrowIfNull(amendment);
        ArgumentNullException.ThrowIfNull(actor);
        if (amendment.AcknowledgedUtc is not null || !actor.IsPerson || amendment.AuthorId == actor.UserId)
        {
            return false;
        }
        if (actor.IsSupervisor || handover.AcknowledgedById == actor.UserId)
        {
            return true;
        }
        return handover.RecipientId is { } recipient ? recipient == actor.UserId : isMember;
    }

    /// <summary>Members of the team (and supervisors) work on the follow-ups of submitted handovers.</summary>
    public static bool CanWorkOn(FollowUp followUp, Handover handover, Actor actor, bool isMember) =>
        handover.Status != HandoverStatus.Draft && (actor.IsSupervisor || isMember || (actor.UserId is not null && followUp.AssigneeId == actor.UserId));
}

/// <summary>Adds entries to the audit trail, in the same save as the change they describe.</summary>
public static class Audit
{
    public static void Add(HandoverDbContext db, Actor actor, DateTime utc, string action, int? handoverId = null, string? target = null,
        string? detail = null, bool isDemo = false)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actor);
        db.AuditEntries.Add(new AuditEntry
        {
            Utc = utc,
            ActorId = actor.UserId,
            ActorName = actor.Name.Length > 120 ? actor.Name[..120] : actor.Name,
            Action = action,
            HandoverId = handoverId,
            Target = target,
            Detail = detail is { Length: > AuditEntry.DetailMaxLength } ? detail[..AuditEntry.DetailMaxLength] : detail,
            IsDemo = isDemo,
        });
    }
}
