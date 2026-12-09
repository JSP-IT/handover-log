using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class RetentionTests
{
    [Fact]
    public async Task Old_handovers_and_audit_entries_are_deleted_but_open_follow_ups_keep_theirs()
    {
        await using var app = await CreateAsync();
        var team = await app.TeamAsync("Warehouse");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        var colleague = await app.UserAsync("Colleague", UserRole.Employee, team);

        var done = await app.SubmittedAsync(author, team, "Old and finished");
        await app.Handovers.AcknowledgeAsync(As(colleague), done.Id, null, null);
        await app.Handovers.AmendAsync(As(author), done.Id, "Reason", "Text");
        var followUpId = (await app.LoadAsync(done.Id)).FollowUps.Single().Id;
        await app.Handovers.CompleteFollowUpAsync(As(colleague), followUpId, null);
        var open = await app.SubmittedAsync(author, team, "Old with an open follow-up");

        app.Time.Advance(TimeSpan.FromDays(400));
        var recent = await app.SubmittedAsync(author, team, "Recent");
        await app.Admin.SaveSettingsAsync(As(await app.UserAsync("Admin", UserRole.Admin)), new()
        {
            OrganizationName = "Example Ltd",
            TimeZoneId = "Europe/Helsinki",
            HandoverRetentionDays = 365,
            AuditRetentionDays = 365,
        });

        var (handovers, audit) = await app.Services.GetRequiredService<RetentionService>().PurgeAsync();

        Assert.Equal(1, handovers);
        Assert.True(audit > 0);
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(["Old with an open follow-up", "Recent"], await db.Handovers.OrderBy(h => h.Id).Select(h => h.Title).ToListAsync());
        Assert.Equal(0, await db.Amendments.CountAsync());
        Assert.Equal([open.Id, recent.Id], await db.FollowUps.OrderBy(f => f.HandoverId).Select(f => f.HandoverId).ToListAsync());
        Assert.Contains(await db.AuditEntries.ToListAsync(), e => e.Action == AuditActions.RetentionDeleted && e.Detail == "1");
        Assert.DoesNotContain(await db.AuditEntries.ToListAsync(), e => e.HandoverId == done.Id);
        Assert.Contains(await db.AuditEntries.ToListAsync(), e => e.HandoverId == recent.Id);
    }

    [Fact]
    public async Task Delivered_webhooks_and_idempotency_keys_are_deleted_after_their_periods()
    {
        await using var app = await CreateAsync();
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var endpoint = new WebhookEndpoint { Url = "https://hooks.example.com/in", ProtectedSecret = "x", CreatedUtc = StartTime.UtcDateTime };
            db.WebhookEndpoints.Add(endpoint);
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                Endpoint = endpoint,
                EventId = Guid.NewGuid(),
                EventType = "t",
                Payload = "{}",
                CreatedUtc = StartTime.UtcDateTime,
                Status = DeliveryStatus.Delivered,
            });
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                Endpoint = endpoint,
                EventId = Guid.NewGuid(),
                EventType = "t",
                Payload = "{}",
                CreatedUtc = StartTime.UtcDateTime,
                Status = DeliveryStatus.Pending,
            });
            db.IdempotencyRecords.Add(new IdempotencyRecord { Client = "key:1", Key = "a", RequestHash = "h", Response = "{}", CreatedUtc = StartTime.UtcDateTime });
            await db.SaveChangesAsync();
        }

        app.Time.Advance(TimeSpan.FromDays(31));
        await app.Services.GetRequiredService<RetentionService>().PurgeAsync();

        await using var check = await app.Db.CreateDbContextAsync();
        Assert.Equal(DeliveryStatus.Pending, (await check.WebhookDeliveries.SingleAsync()).Status);
        Assert.Equal(0, await check.IdempotencyRecords.CountAsync());
    }
}
