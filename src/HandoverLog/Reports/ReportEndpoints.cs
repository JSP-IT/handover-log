using System.Globalization;
using HandoverLog.Auth;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;

namespace HandoverLog.Reports;

/// <summary>
/// The PDF and CSV downloads. They show only what the signed-in person may see, with the same filters as the history
/// and follow-up pages.
/// </summary>
public static class ReportEndpoints
{
    /// <summary>The most handovers in a PDF list; a CSV holds more.</summary>
    public const int MaxPdfRows = 500;

    public const int MaxCsvRows = 5000;

    public static void Map(WebApplication app)
    {
        var reports = app.MapGroup("/reports").RequireAuthorization();

        reports.MapGet("/handovers/{id:int}.pdf", async (int id, HttpContext context, HandoverService handovers, SettingsService settings, CancellationToken ct) =>
        {
            var view = await handovers.GetAsync(context.User.Actor(), id, ct);
            if (view is null)
            {
                return Results.NotFound();
            }
            var language = Text.CurrentLanguage;
            var pdf = HandoverPdf.Handover(view, Organization(settings, language), language, settings.Clock.UtcNow);
            return File(context, pdf, "application/pdf", $"handover-{id}.pdf");
        });

        reports.MapGet("/handovers.pdf", async (HttpContext context, HandoverService handovers, SettingsService settings, CancellationToken ct) =>
        {
            var actor = context.User.Actor();
            var query = ReportQueries.FromRequest(context.Request);
            var items = await handovers.ReportAsync(actor, query, MaxPdfRows + 1, ct);
            var truncated = items.Count > MaxPdfRows;
            var language = Text.CurrentLanguage;
            var filters = await DescribeAsync(query, handovers, actor, language, ct);
            var pdf = HandoverPdf.History(items.Take(MaxPdfRows).ToList(), settings.ClockFor, settings.Clock, Organization(settings, language), filters,
                truncated ? MaxPdfRows : null, language);
            return File(context, pdf, "application/pdf", $"handovers-{Stamp(settings)}.pdf");
        });

        reports.MapGet("/handovers.csv", async (HttpContext context, HandoverService handovers, SettingsService settings, CancellationToken ct) =>
        {
            var items = await handovers.ReportAsync(context.User.Actor(), ReportQueries.FromRequest(context.Request), MaxCsvRows, ct);
            var csv = Csv.Handovers(items, settings.ClockFor, Text.CurrentLanguage);
            return File(context, csv, "text/csv; charset=utf-8", $"handovers-{Stamp(settings)}.csv");
        });

        reports.MapGet("/follow-ups.csv", async (HttpContext context, HandoverService handovers, SettingsService settings, CancellationToken ct) =>
        {
            var actor = context.User.Actor();
            var query = FollowUpQueryFrom(context.Request, actor);
            var items = await handovers.FollowUpsAsync(actor, query, ct);
            var csv = Csv.FollowUps(items, settings.ClockFor, Text.CurrentLanguage);
            return File(context, csv, "text/csv; charset=utf-8", $"follow-ups-{Stamp(settings)}.csv");
        });
    }

    /// <summary>The follow-up page's filters: scope (mine, unassigned or all), status (or all), team and words.</summary>
    public static FollowUpQuery FollowUpQueryFrom(HttpRequest request, Actor actor)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var q = request.Query;
        var scope = q["scope"].ToString();
        var status = q["status"].ToString();
        return new FollowUpQuery
        {
            AssigneeId = scope is "" or "mine" ? actor.UserId ?? -1 : null,
            Unassigned = scope == "unassigned",
            Status = status == "all" ? null
                : Enum.TryParse<FollowUpStatus>(status, true, out var s) && Enum.IsDefined(s) ? s : FollowUpStatus.Open,
            TeamId = int.TryParse(q["team"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var team) ? team : null,
            Text = string.IsNullOrWhiteSpace(q["q"]) ? null : q["q"].ToString().Trim(),
            Max = MaxCsvRows,
        };
    }

    private static string Organization(SettingsService settings, string language) =>
        settings.Current.Settings.OrganizationName is { Length: > 0 } name ? name : Text.Get(language, "app.name");

    private static string Stamp(SettingsService settings) => settings.Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The filters in words, for the heading of the PDF list.</summary>
    private static async Task<string> DescribeAsync(HistoryQuery query, HandoverService handovers, Actor actor, string language, CancellationToken ct)
    {
        var parts = new List<string>();
        if (query.TeamId is { } teamId)
        {
            var team = (await handovers.VisibleTeamsAsync(actor, ct)).FirstOrDefault(t => t.Id == teamId);
            parts.Add(team?.Name ?? "?");
            if (query.WorkAreaId is { } areaId && team?.WorkAreas.FirstOrDefault(a => a.Id == areaId) is { } area)
            {
                parts.Add(area.Name);
            }
        }
        if (query.Status is { } status)
        {
            parts.Add(Text.Get(language, "status." + status.ToString().ToLowerInvariant()));
        }
        if (query.Priority is { } priority)
        {
            parts.Add(Text.Get(language, "priority." + priority.ToString().ToLowerInvariant()));
        }
        if (query.From is not null || query.To is not null)
        {
            parts.Add($"{(query.From is { } from ? Formats.Date(from, language) : "")}–{(query.To is { } to ? Formats.Date(to, language) : "")}");
        }
        if (query.OpenFollowUps)
        {
            parts.Add(Text.Get(language, "history.open_followups"));
        }
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            parts.Add($"“{query.Text}”");
        }
        return parts.Count == 0 ? Text.Get(language, "report.no_filters") : string.Join(", ", parts);
    }

    private static IResult File(HttpContext context, byte[] content, string contentType, string fileName)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.File(content, contentType, fileName);
    }
}
