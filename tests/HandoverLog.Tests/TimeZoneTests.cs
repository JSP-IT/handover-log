using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class TimeZoneTests
{
    private static readonly TimeZoneInfo Helsinki = ZoneClock.FindZone("Europe/Helsinki");

    private static ZoneClock Clock(DateTimeOffset now) => new(Helsinki, new ManualTime(now));

    [Fact]
    public void A_time_in_the_spring_gap_is_refused_or_moved_forward()
    {
        // Sunday 28 March 2027: 03:00 becomes 04:00 in Helsinki.
        var clock = Clock(StartTime);
        var gap = new DateTime(2027, 3, 28, 3, 30, 0);
        Assert.Null(clock.ToUtc(gap));
        // Moved forward by the length of the gap: 04:30 summer time.
        Assert.Equal(new DateTime(2027, 3, 28, 1, 30, 0, DateTimeKind.Utc), clock.ToUtc(gap, GapHandling.ShiftForward));
    }

    [Fact]
    public void A_time_in_the_autumn_overlap_is_its_first_occurrence()
    {
        // Sunday 31 October 2027: 04:00 becomes 03:00 in Helsinki, so 03:30 happens twice.
        var clock = Clock(StartTime);
        Assert.Equal(new DateTime(2027, 10, 31, 0, 30, 0, DateTimeKind.Utc), clock.ToUtc(new DateTime(2027, 10, 31, 3, 30, 0)));
    }

    [Fact]
    public void A_night_shift_over_the_change_to_summer_time_lasts_seven_hours()
    {
        var clock = Clock(StartTime);
        var start = clock.ToUtc(new DateTime(2027, 3, 27, 22, 0, 0))!.Value;
        var end = clock.ToUtc(new DateTime(2027, 3, 28, 6, 0, 0))!.Value;
        Assert.Equal(TimeSpan.FromHours(7), end - start);
        Assert.Equal("UTC+02:00", Formats.Offset(Helsinki, start));
        Assert.Equal("UTC+03:00", Formats.Offset(Helsinki, end));
    }

    [Fact]
    public void Periods_show_one_date_unless_they_span_midnight()
    {
        Assert.Equal("22.3.2027 06:00–14:00", Formats.Period(new DateTime(2027, 3, 22, 6, 0, 0), new DateTime(2027, 3, 22, 14, 0, 0), "fi"));
        Assert.Equal("22 Mar 2027 22:00 – 23 Mar 2027 06:00",
            Formats.Period(new DateTime(2027, 3, 22, 22, 0, 0), new DateTime(2027, 3, 23, 6, 0, 0), "en"));
    }

    [Fact]
    public async Task A_team_in_another_time_zone_gets_its_own_shift_times()
    {
        await using var app = await CreateAsync();
        var stockholm = await app.TeamAsync("Stockholm office", "Europe/Stockholm");
        var helsinki = await app.TeamAsync("Helsinki office");

        // 06:00 UTC is 08:00 in Helsinki and 07:00 in Stockholm: both forms end "now", in their own zone.
        var stockholmForm = await app.Handovers.NewFormAsync(stockholm.Id, null);
        var helsinkiForm = await app.Handovers.NewFormAsync(helsinki.Id, null);
        Assert.Equal(StartTime.UtcDateTime, stockholmForm.ShiftEndUtc);
        Assert.Equal(StartTime.UtcDateTime, helsinkiForm.ShiftEndUtc);
        Assert.Equal(7, app.Settings.ClockFor(stockholm).LocalNow.Hour);
        Assert.Equal(8, app.Settings.ClockFor(helsinki).LocalNow.Hour);
    }

    [Fact]
    public async Task The_history_filters_by_days_in_the_organisation_time_zone()
    {
        await using var app = await CreateAsync();
        var team = await app.TeamAsync("Warehouse");
        var author = await app.UserAsync("Author", UserRole.Employee, team);

        // Ends 23:30 on Sunday 21 March in Helsinki, which is 21:30 UTC the same day.
        var late = app.Form(team, "Late shift");
        late.ShiftEndUtc = new DateTime(2027, 3, 21, 21, 30, 0, DateTimeKind.Utc);
        late.ShiftStartUtc = late.ShiftEndUtc.AddHours(-8);
        await app.Handovers.CreateAsync(As(author), late, submit: true);
        // Ends 00:30 on Monday 22 March in Helsinki, which is still Sunday 22:30 UTC.
        var night = app.Form(team, "Night shift");
        night.ShiftEndUtc = new DateTime(2027, 3, 21, 22, 30, 0, DateTimeKind.Utc);
        night.ShiftStartUtc = night.ShiftEndUtc.AddHours(-8);
        await app.Handovers.CreateAsync(As(author), night, submit: true);

        var sunday = await app.Handovers.HistoryAsync(As(author), new HistoryQuery { From = Monday.AddDays(-1), To = Monday.AddDays(-1) });
        Assert.Equal("Late shift", Assert.Single(sunday.Items).Title);
        var monday = await app.Handovers.HistoryAsync(As(author), new HistoryQuery { From = Monday, To = Monday });
        Assert.Equal("Night shift", Assert.Single(monday.Items).Title);
    }

    [Fact]
    public async Task A_shift_must_end_after_it_starts_and_not_be_too_long_or_too_far_ahead()
    {
        await using var app = await CreateAsync();
        var team = await app.TeamAsync("Warehouse");
        var author = await app.UserAsync("Author", UserRole.Employee, team);

        var backwards = app.Form(team);
        (backwards.ShiftStartUtc, backwards.ShiftEndUtc) = (backwards.ShiftEndUtc, backwards.ShiftStartUtc);
        Assert.Equal("shift", (await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.CreateAsync(As(author), backwards, true))).Key);

        var long_ = app.Form(team);
        long_.ShiftStartUtc = long_.ShiftEndUtc.AddDays(-40);
        Assert.Equal("shift", (await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.CreateAsync(As(author), long_, true))).Key);

        var future = app.Form(team);
        future.ShiftStartUtc = future.ShiftEndUtc.AddDays(3);
        future.ShiftEndUtc = future.ShiftStartUtc.AddHours(8);
        Assert.Equal("shift_future", (await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.CreateAsync(As(author), future, true))).Key);
    }
}
