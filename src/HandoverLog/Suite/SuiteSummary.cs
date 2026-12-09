using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>One number on the JSP-IT Business Suite dashboard.</summary>
public sealed record SummaryItem(string Id, string Label, int Value, string Tone, string Url);

/// <summary>The answer of <c>GET /api/suite/summary</c> (integration contract 1).</summary>
public sealed record SummaryResponse(int Contract, string App, IReadOnlyList<SummaryItem> Items);

/// <summary>The counts of the suite summary, before they get their labels and addresses.</summary>
public sealed record SummaryCounts(int ToAcknowledge, int MyFollowUps, int Overdue, int Drafts);

public static class SuiteSummary
{
    public const string Path = "/api/suite/summary";
    public const string App = "handover-log";

    public static void MapSuiteSummary(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }

            var counts = await CountAsync(Actor.For(user), dbFactory, settings, ct);
            return Results.Json(new SummaryResponse(1, App, Items(counts, language, suite.PublicUrl)));
        }).AllowAnonymous();

    /// <summary>
    /// The checks of every suite endpoint (integration contract 1): 404 when single sign-on is off, 401 with
    /// <c>WWW-Authenticate: Bearer</c> for a missing or invalid access token, 503 when the provider cannot be reached and
    /// 403 for a person without a role or with a deactivated user. Otherwise returns the person's user, who may have just
    /// been created, and the language of the labels from Accept-Language. The answers are never cached.
    /// </summary>
    public static async Task<(User? User, string Language, IResult Error)> AuthorizeAsync(HttpContext http, SuiteSettings suite,
        AccountService accounts, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(configuration);

        // Plain API answers: no friendly error pages instead of the status codes.
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }
        if (!suite.Enabled)
        {
            return Refuse(Results.NotFound());
        }

        http.Response.Headers.CacheControl = "no-store";
        var result = await http.AuthenticateAsync(SingleSignOn.BearerScheme);
        if (!result.Succeeded)
        {
            if (result.Failure is not null && SingleSignOn.IsUnavailable(result.Failure))
            {
                return Refuse(Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The single sign-on provider is not reachable."));
            }
            http.Response.Headers.WWWAuthenticate = result.None ? "Bearer" : "Bearer error=\"invalid_token\"";
            return Refuse(Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: result.None ? "A bearer token is required." : "The token is not valid."));
        }

        var identity = SsoIdentity.FromClaims(result.Principal, suite.ClientId);
        if (identity is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            return Refuse(Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The token has no subject."));
        }

        var defaultLanguage = configuration["App:DefaultLanguage"] ?? "fi";
        var language = SingleSignOn.Language(http.Request.Headers.AcceptLanguage.ToString(), defaultLanguage);

        // The role comes from the access token; a new user may be created, as at a sign-in.
        var (user, _, _) = await SingleSignOn.ResolveAsync(accounts, identity, language, signIn: false, ct);
        if (user is null)
        {
            return Refuse(Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "No access to this app."));
        }
        return (user, language, Results.Empty);

        static (User?, string, IResult) Refuse(IResult error) => (null, "fi", error);
    }

    /// <summary>
    /// What waits for the person, as on the start page: handovers they should acknowledge, their own open follow-ups
    /// and the overdue ones among them (due before today in the organisation's time zone), and their drafts. Only
    /// follow-ups of submitted handovers of teams the person sees are counted.
    /// </summary>
    public static async Task<SummaryCounts> CountAsync(Actor actor, IDbContextFactory<HandoverDbContext> dbFactory, SettingsService settings,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(settings);
        var userId = actor.UserId ?? 0;
        var today = settings.Clock.Today;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var memberOf = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);
        var teams = await Access.VisibleTeamsAsync(db, actor, ct);

        var toAcknowledge = await db.Handovers.CountAsync(h => h.Status == HandoverStatus.Submitted && h.AuthorId != userId
            && (h.RecipientId == userId || (h.RecipientId == null && memberOf.Contains(h.TeamId))), ct);

        var mine = db.FollowUps.Where(f => f.AssigneeId == userId && f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft);
        if (teams is not null)
        {
            mine = mine.Where(f => teams.Contains(f.Handover.TeamId));
        }
        var myFollowUps = await mine.CountAsync(ct);
        var overdue = await mine.CountAsync(f => f.DueDate != null && f.DueDate < today, ct);
        var drafts = await db.Handovers.CountAsync(h => h.Status == HandoverStatus.Draft && h.AuthorId == userId, ct);
        return new SummaryCounts(toAcknowledge, myFollowUps, overdue, drafts);
    }

    public static List<SummaryItem> Items(SummaryCounts counts, string language, string publicUrl)
    {
        ArgumentNullException.ThrowIfNull(counts);
        SummaryItem Item(string id, string labelKey, int value, string tone, string path) =>
            new(id, Text.Get(language, labelKey), value, value == 0 ? "neutral" : tone, publicUrl + path);

        return
        [
            Item("to_acknowledge", "suite.to_acknowledge", counts.ToAcknowledge, "warning", "/"),
            Item("my_followups", "suite.my_followups", counts.MyFollowUps, "neutral", "/follow-ups"),
            Item("overdue_followups", "suite.overdue_followups", counts.Overdue, "danger", "/follow-ups"),
            Item("drafts", "suite.drafts", counts.Drafts, "neutral", "/"),
        ];
    }
}
