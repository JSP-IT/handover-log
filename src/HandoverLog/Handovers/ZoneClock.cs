namespace HandoverLog.Handovers;

/// <summary>How to treat a local time that does not exist because the clocks were moved forward.</summary>
public enum GapHandling
{
    /// <summary>The time is rejected.</summary>
    Reject,

    /// <summary>The time moves forward by the length of the gap (03:30 becomes 04:30), as in RFC 5545.</summary>
    ShiftForward,
}

/// <summary>
/// Converts between UTC instants, which the database stores, and the wall-clock time of a time zone (the
/// organisation's or a team's), which people see and enter. Daylight-saving transitions are handled here: a local time
/// that occurs twice (when the clocks go back) means its first occurrence, and a local time that does not exist (when
/// the clocks go forward) is rejected or shifted forward.
/// </summary>
public sealed class ZoneClock(TimeZoneInfo zone, TimeProvider time)
{
    public TimeZoneInfo Zone { get; } = zone;

    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;

    public DateTime LocalNow => ToLocal(UtcNow);

    public DateOnly Today => DateOnly.FromDateTime(LocalNow);

    public DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(ToLocal(utc));

    /// <summary>Minutes from local midnight of the instant's local date (0–1439).</summary>
    public int LocalMinute(DateTime utc)
    {
        var local = ToLocal(utc);
        return (local.Hour * 60) + local.Minute;
    }

    /// <summary>
    /// The UTC instant of a local date and a minute of that day (0–1440; 1440 is the following midnight).
    /// Returns null for a time in a daylight-saving gap when <paramref name="gap"/> is <see cref="GapHandling.Reject"/>.
    /// </summary>
    public DateTime? ToUtc(DateOnly date, int minute, GapHandling gap = GapHandling.Reject)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minute);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minute, 1440);
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).AddMinutes(minute);

        if (Zone.IsInvalidTime(local))
        {
            if (gap == GapHandling.Reject)
            {
                return null;
            }
            // The offset in force before the transition maps the missing time to the instant just after the gap.
            var offsetBefore = Zone.GetUtcOffset(local.AddHours(-6));
            return DateTime.SpecifyKind(local - offsetBefore, DateTimeKind.Utc);
        }

        if (Zone.IsAmbiguousTime(local))
        {
            // The first occurrence of a repeated hour is the one with the larger (daylight-saving) offset.
            var offset = Zone.GetAmbiguousTimeOffsets(local).Max();
            return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, Zone);
    }

    /// <summary>The UTC range [start, end) that covers the local date.</summary>
    public (DateTime Start, DateTime End) DayRange(DateOnly date) =>
        (ToUtc(date, 0, GapHandling.ShiftForward)!.Value, ToUtc(date.AddDays(1), 0, GapHandling.ShiftForward)!.Value);

    /// <summary>The UTC instant of a local date and time, or null for a time in a daylight-saving gap with <see cref="GapHandling.Reject"/>.</summary>
    public DateTime? ToUtc(DateTime local, GapHandling gap = GapHandling.Reject) =>
        ToUtc(DateOnly.FromDateTime(local), (local.Hour * 60) + local.Minute, gap);

    /// <summary>Resolves an IANA (or Windows) time zone id, falling back to UTC for an unknown id.</summary>
    public static TimeZoneInfo FindZone(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
        {
            return zone;
        }
        return TimeZoneInfo.Utc;
    }
}
