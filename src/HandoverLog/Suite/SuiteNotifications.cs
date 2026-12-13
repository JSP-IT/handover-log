using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>A kind of notification that the app can send to the person, with its translated name.</summary>
public sealed record NotificationKind(string Id, string Label);

/// <summary>One notification for the bell and the notification panel of the JSP-IT Business Suite dashboard.</summary>
public sealed record NotificationItem(
    string Id,
    string Kind,
    string Severity,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail,
    string Time,
    string Url);

/// <summary>The answer of <c>GET /api/suite/notifications</c> (integration contract 1).</summary>
public sealed record NotificationsResponse(int Contract, string App, IReadOnlyList<NotificationKind> Kinds, IReadOnlyList<NotificationItem> Items);

/// <summary>
/// What the person must do or know, from the data the app already has: handovers and amendments that wait for their
/// acknowledgement, follow-ups given to them by someone else, and their open follow-ups that are due soon or late. The
/// dashboard keeps the read and dismissed marks; the app only answers what is true now.
/// </summary>
public static partial class SuiteNotifications
{
    public const string Path = "/api/suite/notifications";
    public const int MaxItems = 100;

    public const string HandoverToAcknowledge = "handover_to_acknowledge";
    public const string AmendmentToAcknowledge = "amendment_to_acknowledge";
    public const string FollowUpAssigned = "follow_up_assigned";
    public const string FollowUpDue = "follow_up_due";
    public const string FollowUpOverdue = "follow_up_overdue";

    /// <summary>Every kind, in the order the dashboard's settings list them. Every role can receive each of them.</summary>
    public static readonly IReadOnlyList<string> Kinds = [HandoverToAcknowledge, AmendmentToAcknowledge, FollowUpAssigned, FollowUpDue, FollowUpOverdue];

    /// <summary>Without <c>since</c> the notifications of the last 30 days.</summary>
    public static readonly TimeSpan DefaultRange = TimeSpan.FromDays(30);

    /// <summary>An open follow-up is due soon from the start of the day before its due day (in its team's time zone).</summary>
    public const int DueSoonDays = 1;

    /// <summary>The answer to a <c>since</c> parameter that is not an RFC 3339 time.</summary>
    public const string SinceProblem = "since must be an RFC 3339 date and time with an offset, such as 2026-11-12T08:00:00Z.";

    public static void MapSuiteNotifications(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, IConfiguration configuration, string? since, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var now = settings.Clock.UtcNow;
            if (!TryGetSince(since, now, out var from))
            {
                return SuiteFeed.Invalid(language, SinceProblem);
            }

            var items = await ItemsAsync(Actor.For(user), from, settings, dbFactory, language, suite.PublicUrl, ct);
            return Results.Json(new NotificationsResponse(1, SuiteSummary.App, KindList(language), items));
        }).AllowAnonymous();

    /// <summary>The kinds with their labels in the language.</summary>
    public static List<NotificationKind> KindList(string language) =>
        [.. Kinds.Select(k => new NotificationKind(k, Text.Get(language, "suite.kind." + k)))];

    /// <summary>
    /// Reads <c>since</c>: an RFC 3339 date and time with <c>Z</c> or an offset. Without it, 30 days before now. Gives
    /// the instant in UTC.
    /// </summary>
    public static bool TryGetSince(string? since, DateTime utcNow, out DateTime from)
    {
        from = utcNow - DefaultRange;
        if (string.IsNullOrEmpty(since))
        {
            return true;
        }
        if (since.Length > 40 || !Rfc3339().IsMatch(since)
            || !DateTimeOffset.TryParse(since.ToUpperInvariant(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return false;
        }
        from = parsed.UtcDateTime;
        return true;
    }

    /// <summary>
    /// The person's notifications whose time is from <paramref name="since"/> up to now, newest first, at most
    /// <see cref="MaxItems"/>. Only handovers of teams the person sees count, and nothing the person did themselves.
    /// </summary>
    public static async Task<List<NotificationItem>> ItemsAsync(Actor actor, DateTime since, SettingsService settings,
        IDbContextFactory<HandoverDbContext> dbFactory, string language, string publicUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dbFactory);
        var userId = actor.UserId ?? 0;
        var now = settings.Clock.UtcNow;
        if (userId == 0 || since > now)
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var memberOf = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);
        var result = new List<(DateTime At, NotificationItem Item)>();
        void Add(string id, string kind, string severity, string title, string? detail, DateTime at, ZoneClock clock, int handoverId)
        {
            if (at >= since && at <= now)
            {
                result.Add((at, new NotificationItem(id, kind, severity, SuiteFeed.Limit(title, SuiteFeed.MaxTitle),
                    detail is null ? null : SuiteFeed.Limit(detail, SuiteFeed.MaxDetail), SuiteFeed.Rfc3339(at, clock.Zone),
                    SuiteFeed.HandoverUrl(publicUrl, handoverId))));
            }
        }

        // Handovers submitted to the person, or to their team when there is no recipient, that nobody has acknowledged.
        var handovers = await Access.Visible(db.Handovers.AsNoTracking(), actor, teams).Include(h => h.Team)
            .Where(h => h.Status == HandoverStatus.Submitted && h.AuthorId != userId && h.SubmittedUtc != null
                && h.SubmittedUtc >= since && h.SubmittedUtc <= now
                && (h.RecipientId == userId || (h.RecipientId == null && memberOf.Contains(h.TeamId))))
            .OrderByDescending(h => h.SubmittedUtc).Take(MaxItems).ToListAsync(ct);
        foreach (var h in handovers)
        {
            Add($"handover:{Id(h.Id)}", HandoverToAcknowledge, h.Priority == Priority.Urgent ? "danger" : "warning",
                Text.Format(language, "suite.notify_handover", h.Title), h.Team.Name, h.SubmittedUtc!.Value, settings.ClockFor(h.Team), h.Id);
        }

        // Amendments by someone else to handovers that the person acknowledged or received, not yet acknowledged.
        var amendments = db.Amendments.AsNoTracking().Include(a => a.Handover).ThenInclude(h => h.Team)
            .Where(a => a.AcknowledgedUtc == null && a.AuthorId != userId && a.CreatedUtc >= since && a.CreatedUtc <= now
                && (a.Handover.AcknowledgedById == userId || a.Handover.RecipientId == userId));
        if (teams is not null)
        {
            amendments = amendments.Where(a => teams.Contains(a.Handover.TeamId));
        }
        foreach (var a in await amendments.OrderByDescending(a => a.CreatedUtc).Take(MaxItems).ToListAsync(ct))
        {
            Add($"amendment:{Id(a.Id)}", AmendmentToAcknowledge, "warning", Text.Format(language, "suite.notify_amendment", a.Handover.Title),
                a.Reason, a.CreatedUtc, settings.ClockFor(a.Handover.Team), a.HandoverId);
        }

        // The person's open follow-ups of submitted handovers.
        var followUpQuery = db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team)
            .Where(f => f.AssigneeId == userId && f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft);
        if (teams is not null)
        {
            followUpQuery = followUpQuery.Where(f => teams.Contains(f.Handover.TeamId));
        }
        var followUps = await followUpQuery.OrderBy(f => f.Id).ToListAsync(ct);
        var assignments = await AssignmentsAsync(db, followUps, ct);
        foreach (var f in followUps)
        {
            var clock = settings.ClockFor(f.Handover.Team);
            var detail = $"{f.Handover.Team.Name} · {f.Handover.Title}";
            // Given when the handover was submitted (or the follow-up added to it later), or when it was last reassigned.
            var given = Later(f.CreatedUtc, f.Handover.SubmittedUtc);
            if (assignments.TryGetValue(f.Id, out var reassigned) && reassigned.Utc > given)
            {
                if (reassigned.ActorId != userId)
                {
                    Add($"followup:{Id(f.Id)}:assigned", FollowUpAssigned, "info", Text.Format(language, "suite.notify_followup_assigned", f.Title),
                        detail, reassigned.Utc, clock, f.HandoverId);
                }
            }
            else if (f.Handover.AuthorId != userId)
            {
                Add($"followup:{Id(f.Id)}:assigned", FollowUpAssigned, "info", Text.Format(language, "suite.notify_followup_assigned", f.Title),
                    detail, given, clock, f.HandoverId);
            }

            if (f.DueDate is not { } due)
            {
                continue;
            }
            var today = clock.Today;
            var dueText = Formats.Date(due, language);
            if (due < today)
            {
                // Late from the start of the day after the due day.
                Add($"followup:{Id(f.Id)}:overdue", FollowUpOverdue, "danger", Text.Format(language, "suite.notify_followup_overdue", f.Title),
                    Text.Format(language, "suite.notify_due_detail", dueText, detail), Later(clock.DayRange(due.AddDays(1)).Start, given), clock, f.HandoverId);
            }
            else if (due <= today.AddDays(DueSoonDays))
            {
                Add($"followup:{Id(f.Id)}:due", FollowUpDue, "warning", Text.Format(language, "suite.notify_followup_due", f.Title),
                    Text.Format(language, "suite.notify_due_detail", dueText, detail), Later(clock.DayRange(due.AddDays(-DueSoonDays)).Start, given),
                    clock, f.HandoverId);
            }
        }

        return [.. result.OrderByDescending(e => e.At).ThenBy(e => e.Item.Id, StringComparer.Ordinal).Take(MaxItems).Select(e => e.Item)];
    }

    /// <summary>
    /// The latest reassignment of each follow-up to a person, from the audit trail: when and by whom. A reassignment that
    /// changed only the due date does not count.
    /// </summary>
    private static async Task<Dictionary<int, (DateTime Utc, int? ActorId)>> AssignmentsAsync(HandoverDbContext db, List<FollowUp> followUps,
        CancellationToken ct)
    {
        if (followUps.Count == 0)
        {
            return new Dictionary<int, (DateTime Utc, int? ActorId)>();
        }
        var targets = followUps.Select(HandoverService.FollowUpTarget).ToList();
        var entries = await db.AuditEntries.AsNoTracking()
            .Where(e => e.Action == AuditActions.FollowUpReassigned && e.Target != null && targets.Contains(e.Target) && e.Detail != null)
            .Select(e => new { e.Target, e.Utc, e.ActorId, e.Id, e.Detail }).ToListAsync(ct);
        var byTarget = followUps.ToDictionary(HandoverService.FollowUpTarget, f => f.Id, StringComparer.Ordinal);
        return entries.Where(e => e.Detail!.StartsWith("assignee:", StringComparison.Ordinal)).GroupBy(e => e.Target!)
            .ToDictionary(g => byTarget[g.Key], g => g.OrderByDescending(e => e.Utc).ThenByDescending(e => e.Id).Select(e => (e.Utc, e.ActorId)).First());
    }

    private static DateTime Later(DateTime a, DateTime? b) => b is { } other && other > a ? other : a;

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d{1,9})?([Zz]|[+-]\d{2}:\d{2})$")]
    private static partial Regex Rfc3339();
}
