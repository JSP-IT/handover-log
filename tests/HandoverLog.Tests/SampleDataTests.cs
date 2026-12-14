using System.Globalization;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Tests;

public sealed class SampleDataTests
{
    [Theory]
    [InlineData("fi")]
    [InlineData("en")]
    public async Task The_sample_data_is_a_week_of_consistent_handovers(string language)
    {
        await using var app = await TestApp.CreateAsync();
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await SampleData.SeedAsync(db, app.Time, language);
        }

        await using var check = await app.Db.CreateDbContextAsync();
        Assert.Equal(3, await check.Teams.CountAsync());
        Assert.Equal(8, await check.Users.CountAsync());
        Assert.True(await check.Users.AllAsync(u => u.Email.EndsWith("@example.com") && !u.IsDemo));
        var handovers = await check.Handovers.Include(h => h.Sections).Include(h => h.FollowUps).ToListAsync();
        Assert.True(handovers.Count(h => h.Status == HandoverStatus.Acknowledged) > 10);
        Assert.Equal(3, handovers.Count(h => h.Status == HandoverStatus.Submitted));
        Assert.Single(handovers, h => h.Status == HandoverStatus.Draft);
        Assert.All(handovers, h => Assert.NotEmpty(h.Sections));
        Assert.All(handovers.Where(h => h.Status == HandoverStatus.Acknowledged), h =>
        {
            Assert.NotEqual(h.AuthorId, h.AcknowledgedById);
            Assert.True(h.AcknowledgedUtc > h.SubmittedUtc);
        });
        Assert.All(handovers, h => Assert.True(h.ShiftEndUtc <= app.Time.GetUtcNow().UtcDateTime || h.Status == HandoverStatus.Draft));
        Assert.Equal(2, await check.Amendments.CountAsync());
        Assert.Equal(1, await check.Amendments.CountAsync(a => a.AcknowledgedUtc == null));
        Assert.True(await check.FollowUps.AnyAsync(f => f.Status == FollowUpStatus.Open));
        Assert.True(await check.FollowUps.AnyAsync(f => f.Status == FollowUpStatus.Done));
        Assert.True(await check.AuditEntries.CountAsync() > handovers.Count);

        // The data is usable through the services: someone has something to acknowledge.
        var waiting = 0;
        foreach (var person in await check.Users.Where(u => u.Role == UserRole.Employee).ToListAsync())
        {
            waiting += (await app.Handovers.InboxAsync(Actor.For(person))).ToAcknowledge.Count;
        }
        Assert.True(waiting >= 3);
        var search = await app.Handovers.HistoryAsync(Actor.For(await check.Users.SingleAsync(u => u.Role == UserRole.Supervisor)),
            new HistoryQuery { Text = language == "fi" ? "kylmähuoneen" : "cold room" });
        Assert.NotEmpty(search.Items);

        // The same shift of a team is about something else on consecutive days.
        foreach (var shift in handovers.Where(h => h.Status != HandoverStatus.Draft).GroupBy(h => (h.TeamId, h.ShiftLabel)))
        {
            var titles = shift.OrderBy(h => h.ShiftStartUtc).Select(h => h.Title).ToList();
            for (var i = 1; i < titles.Count; i++)
            {
                Assert.NotEqual(titles[i - 1], titles[i]);
            }
        }
    }

    [Theory]
    [MemberData(nameof(HoursOfTheDay))]
    public async Task Nobody_has_the_same_sample_follow_up_open_twice(DateTimeOffset now)
    {
        foreach (var language in new[] { "en", "fi" })
        {
            await using var app = await TestApp.CreateAsync();
            app.Time.Now = now;
            await using (var db = await app.Db.CreateDbContextAsync())
            {
                await SampleData.SeedAsync(db, app.Time, language);
            }

            await using var check = await app.Db.CreateDbContextAsync();
            var open = await check.FollowUps.Where(f => f.Status == FollowUpStatus.Open)
                .Select(f => new { f.AssigneeId, f.Title }).ToListAsync();
            Assert.NotEmpty(open);
            var duplicates = open.GroupBy(f => (f.AssigneeId, f.Title)).Where(g => g.Count() > 1).Select(g => g.Key.Title).ToList();
            Assert.True(duplicates.Count == 0,
                $"Open twice for one person at {now.ToString("u", CultureInfo.InvariantCulture)} ({language}): {string.Join(", ", duplicates)}");
            Assert.All(await check.FollowUps.Where(f => f.Status == FollowUpStatus.Done).ToListAsync(),
                f => Assert.True(f.CompletedUtc > f.CreatedUtc && f.CompletedUtc <= now.UtcDateTime));
        }
    }

    [Fact]
    public async Task The_Finnish_and_English_sample_data_differ_only_in_the_language()
    {
        async Task<List<string>> Shape(string language)
        {
            await using var app = await TestApp.CreateAsync();
            await using (var db = await app.Db.CreateDbContextAsync())
            {
                await SampleData.SeedAsync(db, app.Time, language);
            }
            await using var check = await app.Db.CreateDbContextAsync();
            var handovers = await check.Handovers.Include(h => h.Author).Include(h => h.AcknowledgedBy).Include(h => h.Amendments)
                .Include(h => h.FollowUps).ThenInclude(f => f.Assignee).ToListAsync();
            return [.. handovers.OrderBy(h => h.ShiftStartUtc).ThenBy(h => h.Author!.Email).Select(h => string.Join(" ",
                h.ShiftStartUtc.ToString("u", CultureInfo.InvariantCulture), h.Author!.Email, h.Status, h.Priority, h.AcknowledgedBy?.Email,
                h.Amendments.Count, string.Join(",", h.FollowUps.OrderBy(f => f.SortOrder).Select(f => $"{f.Assignee?.Email}:{f.Status}:{f.DueDate}"))))];
        }

        Assert.Equal(await Shape("en"), await Shape("fi"));
    }

    /// <summary>
    /// Every hour of the day on which the clocks go forward in Helsinki (28 March 2027) and, at half past, of the day on
    /// which they go back (31 October 2027).
    /// </summary>
    public static TheoryData<DateTimeOffset> HoursOfTheDay()
    {
        var data = new TheoryData<DateTimeOffset>();
        for (var hour = 0; hour < 24; hour++)
        {
            data.Add(new DateTimeOffset(2027, 3, 28, hour, 0, 0, TimeSpan.Zero));
            data.Add(new DateTimeOffset(2027, 10, 31, hour, 30, 0, TimeSpan.Zero));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(HoursOfTheDay))]
    public async Task Every_sample_warehouse_employee_has_something_waiting_at_any_hour(DateTimeOffset now)
    {
        await using var app = await TestApp.CreateAsync();
        app.Time.Now = now;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await SampleData.SeedAsync(db, app.Time, "en");
        }

        await using var check = await app.Db.CreateDbContextAsync();
        var at = now.ToString("u", CultureInfo.InvariantCulture);
        foreach (var email in new[] { "oliver@example.com", "sofia@example.com", "leo@example.com" })
        {
            var person = Actor.For(await check.Users.SingleAsync(u => u.Email == email));
            var counts = await SuiteSummary.CountAsync(person, app.Db, app.Settings, default);
            Assert.True(counts.MyFollowUps > 0, $"{email} has no open follow-up at {at}.");
            var notifications = await SuiteNotifications.ItemsAsync(person, now.UtcDateTime - SuiteNotifications.DefaultRange, app.Settings, app.Db, "en",
                "https://handovers.example.com", default);
            Assert.True(notifications.Count > 0, $"{email} has no notifications at {at}.");

            // The sample employee of the README always has the latest warehouse handover to acknowledge.
            if (email == "oliver@example.com")
            {
                Assert.True(counts.ToAcknowledge > 0, $"{email} has no handover to acknowledge at {at}.");
            }
        }
    }
}
