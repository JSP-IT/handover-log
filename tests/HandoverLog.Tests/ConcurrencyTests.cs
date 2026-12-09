using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class ConcurrencyTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static async Task<string?> AttemptAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (HandoverException e)
        {
            return e.Key;
        }
    }

    [Fact]
    public async Task Of_many_simultaneous_acknowledgements_exactly_one_succeeds()
    {
        var team = await app.TeamAsync("Warehouse");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        var members = new List<User>();
        for (var i = 0; i < 6; i++)
        {
            members.Add(await app.UserAsync($"Member{i}", UserRole.Employee, team));
        }
        var handover = await app.SubmittedAsync(author, team);

        var results = await Task.WhenAll(members.Select(m => Task.Run(() =>
            AttemptAsync(() => app.Handovers.AcknowledgeAsync(As(m), handover.Id, handover.Version, null)))));

        Assert.Single(results, r => r is null);
        Assert.All(results.Where(r => r is not null), r => Assert.Equal("already_acknowledged", r));
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(1, await db.AuditEntries.CountAsync(e => e.Action == AuditActions.HandoverAcknowledged));
        var saved = await db.Handovers.SingleAsync(h => h.Id == handover.Id);
        Assert.Contains(members, m => m.Id == saved.AcknowledgedById);
    }

    [Fact]
    public async Task Of_simultaneous_amendment_acknowledgements_exactly_one_succeeds()
    {
        var team = await app.TeamAsync("Reception");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        var members = new List<User>();
        for (var i = 0; i < 4; i++)
        {
            members.Add(await app.UserAsync($"Member{i}", UserRole.Employee, team));
        }
        var handover = await app.SubmittedAsync(author, team);
        await app.Handovers.AcknowledgeAsync(As(members[0]), handover.Id, null, null);
        var amendment = await app.Handovers.AmendAsync(As(author), handover.Id, "Correction", "Two pallets, not one.");

        var results = await Task.WhenAll(members.Select(m => Task.Run(() =>
            AttemptAsync(() => app.Handovers.AcknowledgeAmendmentAsync(As(m), amendment.Id)))));

        Assert.Single(results, r => r is null);
        Assert.All(results.Where(r => r is not null), r => Assert.Equal("already_acknowledged", r));
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(1, await db.AuditEntries.CountAsync(e => e.Action == AuditActions.AmendmentAcknowledged));
    }

    [Fact]
    public async Task An_edit_and_an_acknowledgement_at_the_same_moment_do_not_both_win()
    {
        var team = await app.TeamAsync("Facilities");
        var author = await app.UserAsync("Author", UserRole.Employee, team);
        var colleague = await app.UserAsync("Colleague", UserRole.Employee, team);
        for (var round = 0; round < 5; round++)
        {
            var handover = await app.SubmittedAsync(author, team, $"Round {round}");
            var form = HandoverService.FormOf(await app.LoadAsync(handover.Id));
            form.Summary = "Edited at the same moment";

            var results = await Task.WhenAll(
                Task.Run(() => AttemptAsync(() => app.Handovers.UpdateAsync(As(author), handover.Id, handover.Version, form, false))),
                Task.Run(() => AttemptAsync(() => app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, handover.Version, null))));

            // Either the edit came first (and the acknowledgement of the old version is refused), or the
            // acknowledgement did (and the edit is refused). Never both.
            Assert.Single(results, r => r is null);
            var saved = await app.LoadAsync(handover.Id);
            if (results[0] is null)
            {
                Assert.Equal(HandoverStatus.Submitted, saved.Status);
                Assert.Equal("Edited at the same moment", saved.Summary);
            }
            else
            {
                Assert.Equal(HandoverStatus.Acknowledged, saved.Status);
                Assert.True(results[0] is "locked" or "conflict", results[0]);
                Assert.NotEqual("Edited at the same moment", saved.Summary);
            }
        }
    }
}
