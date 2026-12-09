using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;

namespace HandoverLog.Components;

/// <summary>How the pages show times, states and refusals.</summary>
public static class Display
{
    /// <summary>A shift in the team's local time, such as "22.3.2027 06:00–14:00".</summary>
    public static string Period(ZoneClock clock, DateTime startUtc, DateTime endUtc)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return Formats.Period(clock.ToLocal(startUtc), clock.ToLocal(endUtc));
    }

    public static string When(ZoneClock clock, DateTime utc)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return Formats.DateTime(clock.ToLocal(utc));
    }

    public static string When(ZoneClock clock, DateTime? utc) => utc is { } value ? When(clock, value) : "";

    public static string StatusClass(HandoverStatus status) => status switch
    {
        HandoverStatus.Acknowledged => "badge badge-ok",
        HandoverStatus.Submitted => "badge badge-warn",
        _ => "badge",
    };

    public static string PriorityClass(Priority priority) => priority switch
    {
        Domain.Priority.Urgent => "badge badge-busy",
        Domain.Priority.High => "badge badge-warn",
        _ => "badge",
    };

    public static string FollowUpClass(FollowUpStatus status) => status switch
    {
        Domain.FollowUpStatus.Done => "badge badge-ok",
        Domain.FollowUpStatus.Cancelled => "badge",
        _ => "badge badge-brand",
    };

    public static string Status(Text text, HandoverStatus status)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["status." + status.ToString().ToLowerInvariant()];
    }

    public static string Priority(Text text, Priority priority)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["priority." + priority.ToString().ToLowerInvariant()];
    }

    public static string FollowUpStatus(Text text, FollowUpStatus status)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["followup_status." + status.ToString().ToLowerInvariant()];
    }

    /// <summary>The message of a refusal, with its detail (such as the name of a section) when it has one.</summary>
    public static string Error(Text text, HandoverException error)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(error);
        return error.Detail is null ? text["error." + error.Key] : text["error." + error.Key, error.Detail];
    }

    /// <summary>Whether a follow-up is past its due date in the team's time zone.</summary>
    public static bool Overdue(FollowUp followUp, ZoneClock clock)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(clock);
        return followUp.Status == Domain.FollowUpStatus.Open && followUp.DueDate is { } due && due < clock.Today;
    }

    /// <summary>The value for a datetime-local input.</summary>
    public static string LocalInput(DateTime local) => local.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The IANA time zones for the settings and team forms, with the current one included.</summary>
    public static List<string> TimeZones(string? current) =>
        [.. TimeZoneInfo.GetSystemTimeZones()
            .Select(z => TimeZoneInfo.TryConvertWindowsIdToIanaId(z.Id, out var iana) ? iana : z.Id)
            .Append(current ?? "UTC")
            .Where(z => z.Contains('/', StringComparison.Ordinal) || z == "UTC")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
}
