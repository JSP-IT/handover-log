using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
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
    }
}
