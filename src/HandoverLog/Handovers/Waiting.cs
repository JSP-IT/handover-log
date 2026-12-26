using HandoverLog.Data;
using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Handovers;

/// <summary>
/// What waits for one person: the one rule behind the lists of the start page, the numbers of the suite dashboard and its
/// "Today" (feed and agenda), so that the three cannot differ. Only handovers that the person can open count.
/// </summary>
public sealed class Waiting
{
    private readonly HandoverDbContext db;
    private readonly int userId;
    private readonly HashSet<int>? teams;
    private readonly List<int> memberOf;

    private Waiting(HandoverDbContext db, int userId, HashSet<int>? teams, List<int> memberOf)
    {
        this.db = db;
        this.userId = userId;
        this.teams = teams;
        this.memberOf = memberOf;
    }

    public static async Task<Waiting> ForAsync(HandoverDbContext db, Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actor);
        var userId = actor.UserId ?? 0;
        var memberOf = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);
        return new Waiting(db, userId, await Access.VisibleTeamsAsync(db, actor, ct), memberOf);
    }

    /// <summary>Submitted handovers of others, given to the person, or to their team when there is no recipient.</summary>
    public IQueryable<Handover> Handovers()
    {
        var query = db.Handovers.AsNoTracking().Where(h => h.Status == HandoverStatus.Submitted && h.AuthorId != userId
            && (h.RecipientId == userId || (h.RecipientId == null && memberOf.Contains(h.TeamId))));
        return teams is null ? query : query.Where(h => teams.Contains(h.TeamId));
    }

    /// <summary>
    /// Amendments by others that nobody has acknowledged, to handovers that the person acknowledged or received, or that
    /// went to their whole team.
    /// </summary>
    public IQueryable<Amendment> Amendments()
    {
        var query = db.Amendments.AsNoTracking().Where(a => a.AcknowledgedUtc == null && a.AuthorId != userId
            && (a.Handover.AcknowledgedById == userId || a.Handover.RecipientId == userId
                || (a.Handover.RecipientId == null && memberOf.Contains(a.Handover.TeamId))));
        return teams is null ? query : query.Where(a => teams.Contains(a.Handover.TeamId));
    }

    /// <summary>The person's own open follow-ups of submitted handovers, with and without a due date.</summary>
    public IQueryable<FollowUp> FollowUps()
    {
        var query = db.FollowUps.AsNoTracking()
            .Where(f => f.AssigneeId == userId && f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft);
        return teams is null ? query : query.Where(f => teams.Contains(f.Handover.TeamId));
    }
}
