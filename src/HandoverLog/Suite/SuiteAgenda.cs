using System.Globalization;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>The answer of <c>GET /api/suite/agenda</c> (integration contract 1).</summary>
public sealed record AgendaResponse(int Contract, string App, string From, string To, IReadOnlyList<FeedItem> Items);

/// <summary>
/// The person's agenda over a range of days, for the calendars of JSP-IT Business Suite: the same agenda items as in the
/// feed (the person's open follow-ups by their due day), with the same ids, for every day from <c>from</c> to <c>to</c>.
/// </summary>
public static class SuiteAgenda
{
    public const string Path = "/api/suite/agenda";
    public const int MaxItems = 500;
    public const int MaxDays = 92;

    public static void MapSuiteAgenda(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, TimeProvider time, IConfiguration configuration, string? from, string? to, string? tz, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            if (!TryGetRange(from, to, tz, settings.Clock, time, out var clock, out var first, out var last, out var problem))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: problem);
            }

            var items = await ItemsAsync(Actor.For(user), first, last, clock, dbFactory, language, suite.PublicUrl, ct);
            return Results.Json(new AgendaResponse(1, SuiteSummary.App, Day(first), Day(last), items));
        }).AllowAnonymous();

    /// <summary>The person's open follow-ups due from <paramref name="first"/> to <paramref name="last"/>: at most 500, the earliest first.</summary>
    public static async Task<List<FeedItem>> ItemsAsync(Actor actor, DateOnly first, DateOnly last, ZoneClock clock,
        IDbContextFactory<HandoverDbContext> dbFactory, string language, string publicUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var agenda = await SuiteFeed.AgendaAsync(db, actor, first, last, clock, language, publicUrl, MaxItems, ct);
        return SuiteFeed.Sorted(agenda, MaxItems);
    }

    /// <summary>
    /// Reads the <c>from</c> and <c>to</c> (YYYY-MM-DD, both required, at most 92 days inclusive) and <c>tz</c> (an IANA
    /// time zone; without it the organisation's) parameters.
    /// </summary>
    public static bool TryGetRange(string? from, string? to, string? tz, ZoneClock organisation, TimeProvider time, out ZoneClock clock,
        out DateOnly first, out DateOnly last, out string problem)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        clock = organisation;
        last = default;
        problem = "";
        if (!TryParse(from, out first) || !TryParse(to, out last))
        {
            problem = "from and to are required, as dates in the form YYYY-MM-DD.";
            return false;
        }
        if (last < first)
        {
            problem = "to must not be before from.";
            return false;
        }
        if (last.DayNumber - first.DayNumber + 1 > MaxDays)
        {
            problem = $"The range can have at most {MaxDays.ToString(CultureInfo.InvariantCulture)} days.";
            return false;
        }
        if (SuiteFeed.ClockFor(tz, organisation, time) is not { } requested)
        {
            problem = SuiteFeed.ZoneProblem;
            return false;
        }
        clock = requested;
        return true;
    }

    private static bool TryParse(string? value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
