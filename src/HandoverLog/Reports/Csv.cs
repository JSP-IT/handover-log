using System.Globalization;
using System.Text;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;

namespace HandoverLog.Reports;

/// <summary>
/// CSV reports that open in a spreadsheet: UTF-8 with a byte order mark, a semicolon between fields in Finnish and a
/// comma in English (the list separators of those spreadsheet locales), and protection against formula injection.
/// </summary>
public static class Csv
{
    /// <summary>The field separator for a language.</summary>
    public static char Separator(string language) => Text.Normalize(language) == "fi" ? ';' : ',';

    /// <summary>
    /// One field. Text that a spreadsheet would run as a formula (starting with =, +, -, @, a tab or a carriage return)
    /// gets a leading apostrophe; fields with the separator, quotes or line breaks are quoted.
    /// </summary>
    public static string Field(string? value, char separator)
    {
        var text = value ?? "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }
        return text.IndexOfAny([separator, '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    public static byte[] Write(string language, IEnumerable<string> header, IEnumerable<IEnumerable<string?>> rows)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(rows);
        var separator = Separator(language);
        var text = new StringBuilder();
        void Line(IEnumerable<string?> fields) =>
            text.Append(string.Join(separator, fields.Select(f => Field(f, separator)))).Append("\r\n");
        Line(header);
        foreach (var row in rows)
        {
            Line(row);
        }
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>A local time that every spreadsheet understands: "2027-03-22 14:00".</summary>
    public static string Time(ZoneClock clock, DateTime? utc)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return utc is { } value ? clock.ToLocal(value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
    }

    /// <summary>One row per handover, times in the team's time zone.</summary>
    public static byte[] Handovers(IEnumerable<Handover> handovers, Func<Team, ZoneClock> clockFor, string language)
    {
        ArgumentNullException.ThrowIfNull(handovers);
        ArgumentNullException.ThrowIfNull(clockFor);
        string T(string key) => Text.Get(language, key);
        string[] header =
        [
            T("report.id"), T("handover.team"), T("handover.work_area"), T("handover.title"), T("handover.shift_label"),
            T("handover.shift_start"), T("handover.shift_end"), T("report.time_zone"), T("handover.priority"), T("history.status"),
            T("handover.author"), T("handover.recipient"), T("handover.submitted"), T("handover.acknowledged"), T("report.acknowledged_by"),
            T("report.completed_count"), T("report.outstanding_count"), T("handover.open_followups"), T("amendment.title"), T("handover.summary"),
        ];
        var rows = handovers.Select(h =>
        {
            var clock = clockFor(h.Team);
            return new string?[]
            {
                h.Id.ToString(CultureInfo.InvariantCulture), h.Team.Name, h.WorkArea?.Name, h.Title, h.ShiftLabel,
                Time(clock, h.ShiftStartUtc), Time(clock, h.ShiftEndUtc), clock.Zone.Id,
                T("priority." + h.Priority.ToString().ToLowerInvariant()), T("status." + h.Status.ToString().ToLowerInvariant()),
                h.Author?.Name ?? h.SourceName, h.Recipient?.Name, Time(clock, h.SubmittedUtc), Time(clock, h.AcknowledgedUtc), h.AcknowledgedBy?.Name,
                Count(h.Activities.Count(a => a.IsDone)), Count(h.Activities.Count(a => !a.IsDone)),
                Count(h.FollowUps.Count(f => f.Status == FollowUpStatus.Open)), Count(h.Amendments.Count), h.Summary,
            };
        });
        return Write(language, header, rows);
    }

    /// <summary>One row per follow-up, with the handover it came from.</summary>
    public static byte[] FollowUps(IEnumerable<FollowUp> followUps, Func<Team, ZoneClock> clockFor, string language)
    {
        ArgumentNullException.ThrowIfNull(followUps);
        ArgumentNullException.ThrowIfNull(clockFor);
        string T(string key) => Text.Get(language, key);
        string[] header =
        [
            T("report.id"), T("report.handover"), T("handover.team"), T("followup.what"), T("followup.detail"), T("followup.assignee"),
            T("followup.due"), T("handover.priority"), T("history.status"), T("report.closed"), T("report.closed_by"), T("report.note"),
        ];
        var rows = followUps.Select(f =>
        {
            var clock = clockFor(f.Handover.Team);
            return new string?[]
            {
                f.HandoverId.ToString(CultureInfo.InvariantCulture), f.Handover.Title, f.Handover.Team.Name, f.Title, f.Detail,
                f.Assignee?.Name ?? T("followup.unassigned"), f.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                T("priority." + f.Priority.ToString().ToLowerInvariant()), T("followup_status." + f.Status.ToString().ToLowerInvariant()),
                Time(clock, f.CompletedUtc), f.CompletedBy?.Name, f.CompletionNote,
            };
        });
        return Write(language, header, rows);
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
