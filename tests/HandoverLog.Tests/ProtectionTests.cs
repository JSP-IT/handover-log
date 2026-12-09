using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

/// <summary>The database itself refuses silent changes to acknowledged handovers, amendments and the audit trail.</summary>
public sealed class ProtectionTests : IAsyncLifetime
{
    private TestApp app = null!;
    private Handover handover = null!;
    private User author = null!;
    private User colleague = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        var team = await app.TeamAsync("Reception");
        author = await app.UserAsync("Emma", UserRole.Employee, team);
        colleague = await app.UserAsync("Mike", UserRole.Employee, team);
        handover = await app.SubmittedAsync(author, team, assigneeId: colleague.Id);
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, null, null);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<DbUpdateException> RefusedAsync(Action<HandoverDbContext> change)
    {
        await using var db = await app.Db.CreateDbContextAsync();
        change(db);
        return await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task The_content_of_an_acknowledged_handover_cannot_be_changed()
    {
        var error = await RefusedAsync(db =>
        {
            var row = db.Handovers.Single(h => h.Id == handover.Id);
            row.Summary = "Silently rewritten";
        });
        Assert.True(DatabaseErrors.IsLocked(error));

        var ack = await RefusedAsync(db =>
        {
            var row = db.Handovers.Single(h => h.Id == handover.Id);
            row.AcknowledgedUtc = row.AcknowledgedUtc!.Value.AddHours(-3);
        });
        Assert.True(DatabaseErrors.IsLocked(ack));
    }

    [Fact]
    public async Task Sections_activities_and_follow_ups_cannot_be_added_or_rewritten()
    {
        Assert.True(DatabaseErrors.IsLocked(await RefusedAsync(db =>
            db.Add(new HandoverSection { HandoverId = handover.Id, Title = "Added later", SortOrder = 9 }))));
        Assert.True(DatabaseErrors.IsLocked(await RefusedAsync(db => db.Activities.Single(a => a.HandoverId == handover.Id).Text = "Changed")));
        Assert.True(DatabaseErrors.IsLocked(await RefusedAsync(db => db.FollowUps.Single(f => f.HandoverId == handover.Id).Title = "Changed")));
        Assert.True(DatabaseErrors.IsLocked(await RefusedAsync(db =>
            db.FollowUps.Add(new FollowUp { HandoverId = handover.Id, Title = "Added later" }))));
    }

    [Fact]
    public async Task Work_on_follow_ups_and_new_amendments_are_still_allowed()
    {
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var followUp = db.FollowUps.Single(f => f.HandoverId == handover.Id);
            followUp.Status = FollowUpStatus.Done;
            followUp.CompletedById = colleague.Id;
            var row = db.Handovers.Single(h => h.Id == handover.Id);
            row.SearchText += "\nextra";
            row.Version++;
            await db.SaveChangesAsync();
        }
        await app.Handovers.AmendAsync(As(author), handover.Id, "Correction", "The seal was replaced, not repaired.");
    }

    [Fact]
    public async Task Amendments_cannot_be_rewritten_and_are_acknowledged_only_once()
    {
        var amendment = await app.Handovers.AmendAsync(As(author), handover.Id, "Correction", "Original text");
        Assert.True(DatabaseErrors.IsAppendOnly(await RefusedAsync(db => db.Amendments.Single(a => a.Id == amendment.Id).Text = "Rewritten")));

        await app.Handovers.AcknowledgeAmendmentAsync(As(colleague), amendment.Id);
        Assert.True(DatabaseErrors.IsAppendOnly(await RefusedAsync(db => db.Amendments.Single(a => a.Id == amendment.Id).AcknowledgedById = author.Id)));
    }

    [Fact]
    public async Task Audit_entries_cannot_be_changed()
    {
        Assert.True(DatabaseErrors.IsAppendOnly(await RefusedAsync(db => db.AuditEntries.First().Detail = "Rewritten")));
        Assert.True(DatabaseErrors.IsAppendOnly(await RefusedAsync(db => db.AuditEntries.First().Utc = DateTime.UtcNow)));
    }

    [Fact]
    public async Task Deleting_a_user_clears_the_person_of_their_audit_entries_but_keeps_the_name()
    {
        var admin = await app.UserAsync("Helen", UserRole.Admin);
        var other = await app.UserAsync("Temp", UserRole.Admin);
        await app.Admin.SaveSettingsAsync(As(other), new AdminService.SettingsForm
        {
            OrganizationName = "Example Ltd",
            TimeZoneId = "Europe/Helsinki",
            HandoverRetentionDays = 365,
            AuditRetentionDays = 730,
        });
        await app.Admin.DeleteUserAsync(As(admin), other.Id);

        await using var db = await app.Db.CreateDbContextAsync();
        var entry = await db.AuditEntries.SingleAsync(e => e.Action == AuditActions.SettingsSaved);
        Assert.Null(entry.ActorId);
        Assert.Equal("Temp", entry.ActorName);
    }

    [Fact]
    public async Task The_service_reports_a_refusal_of_the_database_as_locked()
    {
        // As if the handover had been acknowledged after the page was loaded but the page still allowed editing.
        var team = await app.TeamAsync("Night");
        await app.JoinAsync(author, team);
        var other = await app.SubmittedAsync(author, team);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Handovers.Where(h => h.Id == other.Id).ExecuteUpdateAsync(s => s
                .SetProperty(h => h.AcknowledgedUtc, DateTime.UtcNow).SetProperty(h => h.AcknowledgedById, colleague.Id));
        }
        var form = HandoverService.FormOf(await app.LoadAsync(other.Id));
        form.Title = "Changed";
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.UpdateAsync(As(author), other.Id, other.Version, form, false));
        Assert.Equal("locked", error.Key);
    }
}
