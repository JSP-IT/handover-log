using System.Globalization;
using System.Text.Json.Serialization;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>One item of the JSP-IT Business Suite dashboard's "Today" feed.</summary>
public sealed record FeedItem(
    string Id,
    string Kind,
    string Time,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? End,
    bool AllDay,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail,
    string Tone,
    string Url);

/// <summary>The answer of <c>GET /api/suite/feed</c> (integration contract 1).</summary>
public sealed record FeedResponse(int Contract, string App, string Date, IReadOnlyList<FeedItem> Items);

public static class SuiteFeed
{
    public const string Path = "/api/suite/feed";
    public const int MaxItems = 50;
    public const int MaxTitle = 160;
    public const int MaxDetail = 200;

    /// <summary>The answer to a <c>tz</c> parameter that is not an IANA time zone.</summary>
    public const string ZoneProblem = "tz must be an IANA time zone, such as Europe/Helsinki.";

    public static void MapSuiteFeed(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, TimeProvider time, IConfiguration configuration, string? date, string? tz, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            if (!TryGetDay(date, tz, settings.Clock, time, out var clock, out var day, out var problem))
            {
                return Invalid(language, problem);
            }

            var items = await ItemsAsync(Actor.For(user), day, clock, dbFactory, language, suite.PublicUrl, ct);
            return Results.Json(new FeedResponse(1, SuiteSummary.App, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), items));
        }).AllowAnonymous();

    /// <summary>
    /// 400 <c>validation</c> for a parameter of a suite endpoint: the problem in English as the title, as before, and
    /// the translated <c>message</c>.
    /// </summary>
    public static IResult Invalid(string language, string problem) =>
        SuiteErrors.Problem(StatusCodes.Status400BadRequest, "validation", Text.Get(language, "error.api_validation"), problem);

    /// <summary>
    /// The person's day, as on the start page. Agenda: their open follow-ups due on the day. Activity, up to now:
    /// handovers submitted during the day that the person should acknowledge, the person's own handovers that someone
    /// acknowledged during the day, and amendments added during the day to handovers the person acknowledged. Only
    /// handovers of teams the person sees.
    /// </summary>
    public static async Task<List<FeedItem>> ItemsAsync(Actor actor, DateOnly day, ZoneClock clock, IDbContextFactory<HandoverDbContext> dbFactory,
        string language, string publicUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(dbFactory);
        var (start, end) = clock.DayRange(day);
        var now = clock.UtcNow;
        var userId = actor.UserId ?? 0;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var agenda = await AgendaAsync(db, actor, day, day, clock, language, publicUrl, MaxItems, ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var memberOf = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);
        var visible = Access.Visible(db.Handovers.AsNoTracking(), actor, teams).Include(h => h.Team);

        var submitted = await visible
            .Where(h => h.SubmittedUtc >= start && h.SubmittedUtc < end && h.SubmittedUtc <= now && h.AuthorId != userId
                && (h.RecipientId == userId || (h.RecipientId == null && memberOf.Contains(h.TeamId))))
            .OrderBy(h => h.SubmittedUtc).ThenBy(h => h.Id).Take(MaxItems).ToListAsync(ct);
        var acknowledged = await visible.Include(h => h.AcknowledgedBy)
            .Where(h => h.AuthorId == userId && h.AcknowledgedById != userId && h.AcknowledgedUtc >= start && h.AcknowledgedUtc < end
                && h.AcknowledgedUtc <= now)
            .OrderBy(h => h.AcknowledgedUtc).ThenBy(h => h.Id).Take(MaxItems).ToListAsync(ct);
        var amendmentQuery = db.Amendments.AsNoTracking().Include(a => a.Handover).ThenInclude(h => h.Team)
            .Where(a => a.Handover.AcknowledgedById == userId && a.AuthorId != userId && a.CreatedUtc >= start && a.CreatedUtc < end && a.CreatedUtc <= now);
        if (teams is not null)
        {
            amendmentQuery = amendmentQuery.Where(a => teams.Contains(a.Handover.TeamId));
        }
        var amendments = await amendmentQuery.OrderBy(a => a.CreatedUtc).ThenBy(a => a.Id).Take(MaxItems).ToListAsync(ct);

        string Id(string kind, int id, string? suffix = null) =>
            $"{kind}:{id.ToString(CultureInfo.InvariantCulture)}" + (suffix is null ? "" : ":" + suffix);

        var activity = submitted.Select(h => (At: h.SubmittedUtc!.Value, Item: new FeedItem(
                Id("handover", h.Id, "submitted"), "activity", Rfc3339(h.SubmittedUtc!.Value, clock.Zone), null, false,
                Limit(Text.Format(language, "suite.feed_submitted", h.Title), MaxTitle), Limit(h.Team.Name, MaxDetail),
                h.Status == HandoverStatus.Submitted ? "warning" : "neutral", HandoverUrl(publicUrl, h.Id))))
            .Concat(acknowledged.Select(h => (At: h.AcknowledgedUtc!.Value, Item: new FeedItem(
                Id("handover", h.Id, "acknowledged"), "activity", Rfc3339(h.AcknowledgedUtc!.Value, clock.Zone), null, false,
                Limit(Text.Format(language, "suite.feed_acknowledged", h.Title), MaxTitle),
                Limit(Text.Format(language, "suite.feed_acknowledged_by", h.AcknowledgedBy?.Name ?? "–"), MaxDetail),
                "good", HandoverUrl(publicUrl, h.Id)))))
            .Concat(amendments.Select(a => (At: a.CreatedUtc, Item: new FeedItem(
                Id("amendment", a.Id), "activity", Rfc3339(a.CreatedUtc, clock.Zone), null, false,
                Limit(Text.Format(language, "suite.feed_amended", a.Handover.Title), MaxTitle), Limit(a.Reason, MaxDetail),
                a.AcknowledgedUtc is null ? "warning" : "neutral", HandoverUrl(publicUrl, a.HandoverId)))));

        return Sorted(agenda.Concat(activity), MaxItems);
    }

    /// <summary>
    /// The person's open follow-ups due from <paramref name="first"/> to <paramref name="last"/> (inclusive), as all-day
    /// agenda items at the start of the due day in the clock's time zone, linked to the handover: at most
    /// <paramref name="max"/>, the earliest first. The feed (one day) and the agenda (a range of days) share them, so a
    /// follow-up has the same id in both.
    /// </summary>
    public static async Task<List<(DateTime At, FeedItem Item)>> AgendaAsync(HandoverDbContext db, Actor actor, DateOnly first, DateOnly last,
        ZoneClock clock, string language, string publicUrl, int max, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(clock);
        var userId = actor.UserId ?? 0;
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);
        var followUps = db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team)
            .Where(f => f.AssigneeId == userId && f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft
                && f.DueDate != null && f.DueDate >= first && f.DueDate <= last);
        if (teams is not null)
        {
            followUps = followUps.Where(f => teams.Contains(f.Handover.TeamId));
        }
        var list = await followUps.OrderBy(f => f.DueDate).ThenBy(f => f.Id).Take(max).ToListAsync(ct);
        var today = clock.Today;
        return [.. list.Select(f =>
        {
            var at = clock.DayRange(f.DueDate!.Value).Start;
            return (at, new FeedItem(
                $"followup:{f.Id.ToString(CultureInfo.InvariantCulture)}",
                "agenda",
                Rfc3339(at, clock.Zone),
                null,
                true,
                Limit(Text.Format(language, "suite.feed_followup_due", f.Title), MaxTitle),
                Limit($"{f.Handover.Team.Name} · {f.Handover.Title}", MaxDetail),
                f.DueDate < today ? "danger" : f.DueDate == today ? "warning" : "neutral",
                HandoverUrl(publicUrl, f.HandoverId)));
        })];
    }

    /// <summary>
    /// The items by their instant, not by the text (the offset can change during the day), then by id; at most
    /// <paramref name="max"/>.
    /// </summary>
    public static List<FeedItem> Sorted(IEnumerable<(DateTime At, FeedItem Item)> items, int max) =>
        [.. items.OrderBy(e => e.At).ThenBy(e => e.Item.Id, StringComparer.Ordinal).Take(max).Select(e => e.Item)];

    /// <summary>The address of a handover's page.</summary>
    public static string HandoverUrl(string publicUrl, int handoverId) =>
        $"{publicUrl}/handovers/{handoverId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Reads the <c>date</c> (YYYY-MM-DD) and <c>tz</c> (an IANA time zone) parameters. Without them the day is today in
    /// the organisation's time zone (Settings). Gives the clock of the time zone that defines the day.
    /// </summary>
    public static bool TryGetDay(string? date, string? tz, ZoneClock organisation, TimeProvider time, out ZoneClock clock, out DateOnly day,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        clock = organisation;
        day = default;
        problem = "";
        if (ClockFor(tz, organisation, time) is not { } requested)
        {
            problem = ZoneProblem;
            return false;
        }
        clock = requested;

        if (string.IsNullOrEmpty(date))
        {
            day = clock.Today;
            return true;
        }
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            problem = "date must be a date in the form YYYY-MM-DD.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// The clock of the <c>tz</c> parameter (an IANA time zone), or the organisation's clock without it; null for a
    /// time zone that is not known.
    /// </summary>
    public static ZoneClock? ClockFor(string? tz, ZoneClock organisation, TimeProvider time) =>
        string.IsNullOrEmpty(tz) ? organisation : FindZone(tz) is { } zone ? new ZoneClock(zone, time) : null;

    /// <summary>An IANA time zone of the system by its id, or null.</summary>
    public static TimeZoneInfo? FindZone(string id) =>
        id.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId ? zone : null;

    /// <summary>A UTC instant in the time zone as RFC 3339 with the offset, to the second: <c>2026-12-07T10:00:00+02:00</c>.</summary>
    public static string Rfc3339(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), zone)
            .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The text cut to at most the given number of characters, with an ellipsis when cut.</summary>
    public static string Limit(string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= max)
        {
            return text;
        }
        var cut = max - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }
        return text[..cut].TrimEnd() + "…";
    }
}
