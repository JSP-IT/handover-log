using System.Globalization;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.AspNetCore.WebUtilities;

namespace HandoverLog.Reports;

/// <summary>The filters of the history in a query string, shared by the history page and the report downloads.</summary>
public static class ReportQueries
{
    public static HistoryQuery Parse(string? text, int? teamId, int? areaId, string? status, string? priority, string? from, string? to,
        bool openFollowUps, int? page) => new()
        {
            Text = string.IsNullOrWhiteSpace(text) ? null : text.Trim(),
            TeamId = teamId,
            WorkAreaId = teamId is null ? null : areaId,
            Status = Enum.TryParse<HandoverStatus>(status, true, out var s) && Enum.IsDefined(s) ? s : null,
            Priority = Enum.TryParse<Priority>(priority, true, out var p) && Enum.IsDefined(p) ? p : null,
            From = Date(from),
            To = Date(to),
            OpenFollowUps = openFollowUps,
            Page = Math.Max(1, page ?? 1),
        };

    /// <summary>The filters from the request's query string.</summary>
    public static HistoryQuery FromRequest(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var q = request.Query;
        int? Int(string key) => int.TryParse(q[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        return Parse(q["q"], Int("team"), Int("area"), q["status"], q["priority"], q["from"], q["to"],
            string.Equals(q["open"], "true", StringComparison.OrdinalIgnoreCase), Int("page"));
    }

    public static string ToQueryString(HistoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var values = new Dictionary<string, string?>();
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            values["q"] = query.Text.Trim();
        }
        if (query.TeamId is { } team)
        {
            values["team"] = team.ToString(CultureInfo.InvariantCulture);
        }
        if (query.WorkAreaId is { } area)
        {
            values["area"] = area.ToString(CultureInfo.InvariantCulture);
        }
        if (query.Status is { } status)
        {
            values["status"] = status.ToString().ToLowerInvariant();
        }
        if (query.Priority is { } priority)
        {
            values["priority"] = priority.ToString().ToLowerInvariant();
        }
        if (query.From is { } from)
        {
            values["from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (query.To is { } to)
        {
            values["to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (query.OpenFollowUps)
        {
            values["open"] = "true";
        }
        if (query.Page > 1)
        {
            values["page"] = query.Page.ToString(CultureInfo.InvariantCulture);
        }
        return values.Count == 0 ? "" : QueryHelpers.AddQueryString("", values);
    }

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
