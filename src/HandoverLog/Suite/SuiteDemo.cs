using System.Text.Json.Serialization;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>
/// Whether demo data is stored, how many demo rows there are, and the public addresses of the example records that other
/// apps' example data can point to. The addresses are left out when there are none.
/// </summary>
public sealed record DemoState(bool Present, int Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Records = null);

/// <summary>The answer of <c>GET</c>, <c>POST</c> and <c>DELETE /api/suite/demo</c> (integration contract 1).</summary>
public sealed record DemoResponse(int Contract, string App, DemoState Demo);

/// <summary>
/// The demo data of JSP-IT Business Suite: <c>GET</c> tells whether it is there (any role), <c>POST</c> adds one fresh set
/// and <c>DELETE</c> removes it (administrators). The checks are those of the summary and the feed.
/// </summary>
public static class SuiteDemo
{
    public const string Path = "/api/suite/demo";

    private const string Refusal = "Only administrators can add or remove the demo data.";

    private static readonly Func<string, string> RefusalMessage = language => Text.Get(language, "error.suite_demo_admin");

    public static void MapSuiteDemo(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return await AnswerAsync(db, suite, await DemoData.CountAsync(db, ct), ct);
        }).AllowAnonymous();

        // POST /api/suite/demo?tz=Europe/Helsinki: the days are relative to today in the time zone (default: the organisation's).
        app.MapPost(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, HandoverChanges changes, TimeProvider time, IConfiguration configuration, string? tz, CancellationToken ct) =>
        {
            var (user, language, error) = await AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, RefusalMessage, ct);
            if (user is null)
            {
                return error;
            }
            if (SuiteFeed.ClockFor(tz, settings.Clock, time) is not { } clock)
            {
                return SuiteFeed.Invalid(language, SuiteFeed.ZoneProblem);
            }

            // An earlier set goes first, so there is always exactly one.
            var items = await DemoData.ReplaceAsync(dbFactory, user.Id, clock, language, ct);
            changes.Publish(0);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return await AnswerAsync(db, suite, items, ct);
        }).AllowAnonymous();

        app.MapDelete(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            HandoverChanges changes, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, RefusalMessage, ct);
            if (user is null)
            {
                return error;
            }

            var items = await DemoData.ClearAsync(dbFactory, ct);
            changes.Publish(0);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return await AnswerAsync(db, suite, items, ct);
        }).AllowAnonymous();
    }

    /// <summary>
    /// The checks of the suite endpoints, and the app's administrator role (from the access token). Others get 403
    /// <c>forbidden</c> with <paramref name="refusal"/> as the title and the translated message.
    /// </summary>
    internal static async Task<(User? User, string Language, IResult Error)> AuthorizeAdminAsync(HttpContext http, SuiteSettings suite,
        AccountService accounts, IConfiguration configuration, string refusal, Func<string, string> message, CancellationToken ct)
    {
        var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
        return user is { IsAdmin: false }
            ? (null, language, SuiteErrors.Problem(StatusCodes.Status403Forbidden, "forbidden", message(language), refusal))
            : (user, language, error);
    }

    /// <summary>The answer, with the address of the evening shift handover about the tablet when it is there and the app knows its own public address.</summary>
    private static async Task<IResult> AnswerAsync(HandoverDbContext db, SuiteSettings suite, int items, CancellationToken ct)
    {
        Dictionary<string, string>? records = null;
        if (items > 0 && suite.PublicUrl.Length > 0 && await ExampleData.EveningHandoverIdAsync(db, ct) is { } id)
        {
            records = new() { ["handover-evening"] = $"{suite.PublicUrl}/handovers/{id}" };
        }
        return Results.Json(new DemoResponse(1, SuiteSummary.App, new DemoState(items > 0, items, records)));
    }
}
