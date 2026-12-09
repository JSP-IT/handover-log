using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class WorkflowTests : IAsyncLifetime
{
    private TestApp app = null!;
    private Team team = null!;
    private User author = null!;
    private User colleague = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        team = await app.TeamAsync("Warehouse", null, "Cold storage");
        author = await app.UserAsync("Olivia", UserRole.Employee, team);
        colleague = await app.UserAsync("Noah", UserRole.Employee, team);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task A_handover_is_written_submitted_and_acknowledged_with_a_complete_audit_trail()
    {
        var handover = await app.Handovers.CreateAsync(As(author), app.Form(team, assigneeId: colleague.Id), submit: false);
        Assert.Equal(HandoverStatus.Draft, handover.Status);
        Assert.Empty(app.Notifier.Events);

        var form = HandoverService.FormOf(await app.LoadAsync(handover.Id));
        form.Summary = "Quiet night. Door seal checked once.";
        await app.Handovers.UpdateAsync(As(author), handover.Id, 1, form, submit: true);

        var view = await app.Handovers.GetAsync(As(colleague), handover.Id);
        Assert.NotNull(view);
        Assert.Equal(HandoverStatus.Submitted, view.Handover.Status);
        Assert.True(view.CanAcknowledge);
        Assert.False(view.CanEdit);

        app.Time.Advance(TimeSpan.FromMinutes(5));
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, view.Handover.Version, "Read, taking over.");

        var done = await app.Handovers.GetAsync(As(author), handover.Id);
        Assert.NotNull(done);
        Assert.Equal(HandoverStatus.Acknowledged, done.Handover.Status);
        Assert.Equal(colleague.Id, done.Handover.AcknowledgedById);
        Assert.Equal(app.Time.GetUtcNow().UtcDateTime, done.Handover.AcknowledgedUtc);
        Assert.Equal("Read, taking over.", done.Handover.AcknowledgementNote);
        Assert.False(done.CanEdit);
        Assert.True(done.CanAmend);
        Assert.Equal(
            [AuditActions.HandoverCreated, AuditActions.HandoverUpdated, AuditActions.HandoverSubmitted, AuditActions.HandoverAcknowledged],
            done.Trail.Select(e => e.Action));
        Assert.Equal(colleague.Name, done.Trail[^1].ActorName);

        Assert.Contains(app.Notifier.Events, e => e.Kind == HandoverEventKind.Submitted);
        Assert.Contains(app.Notifier.Events, e => e.Kind == HandoverEventKind.FollowUpAssigned);
        Assert.Contains(app.Notifier.Events, e => e.Kind == HandoverEventKind.Acknowledged);
    }

    [Fact]
    public async Task Submitting_needs_the_required_sections_but_a_draft_does_not()
    {
        var form = app.Form(team);
        form.Sections[0].Text = " ";
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.CreateAsync(As(author), form, submit: true));
        Assert.Equal("required_section", error.Key);

        var draft = await app.Handovers.CreateAsync(As(author), form, submit: false);
        Assert.Equal(HandoverStatus.Draft, draft.Status);
    }

    [Fact]
    public async Task An_acknowledged_handover_cannot_be_changed_but_can_be_amended()
    {
        var handover = await app.SubmittedAsync(author, team);
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, null, null);
        var current = await app.LoadAsync(handover.Id);

        var form = HandoverService.FormOf(current);
        form.Summary = "Rewritten afterwards";
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.UpdateAsync(As(author), handover.Id, current.Version, form, false));
        Assert.Equal("locked", error.Key);

        var amendment = await app.Handovers.AmendAsync(As(author), handover.Id, "Pallet count", "There were two damaged pallets, not one.");
        var amended = await app.LoadAsync(handover.Id);
        Assert.Equal("Quiet night. The cold room door needs checking.", amended.Summary);
        Assert.Single(amended.Amendments);

        var own = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.AcknowledgeAmendmentAsync(As(author), amendment.Id));
        Assert.Equal("acknowledge_own", own.Key);
        await app.Handovers.AcknowledgeAmendmentAsync(As(colleague), amendment.Id);
        var again = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.AcknowledgeAmendmentAsync(As(colleague), amendment.Id));
        Assert.Equal("already_acknowledged", again.Key);

        var view = await app.Handovers.GetAsync(As(author), handover.Id);
        Assert.NotNull(view);
        Assert.Contains(view.Trail, e => e.Action == AuditActions.HandoverAmended && e.Detail == "Pallet count");
        Assert.Contains(view.Trail, e => e.Action == AuditActions.AmendmentAcknowledged && e.ActorId == colleague.Id);
        Assert.Equal(colleague.Id, view.Handover.Amendments.Single().AcknowledgedById);
    }

    [Fact]
    public async Task A_handover_that_is_not_acknowledged_is_edited_rather_than_amended()
    {
        var handover = await app.SubmittedAsync(author, team);
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.AmendAsync(As(author), handover.Id, "Reason", "Text"));
        Assert.Equal("amend_unlocked", error.Key);
    }

    [Fact]
    public async Task Follow_ups_are_worked_on_after_the_acknowledgement()
    {
        var handover = await app.SubmittedAsync(author, team, assigneeId: colleague.Id);
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, null, null);
        var followUp = (await app.LoadAsync(handover.Id)).FollowUps.Single();

        await app.Handovers.ReassignFollowUpAsync(As(colleague), followUp.Id, author.Id, Monday.AddDays(2));
        await app.Handovers.CompleteFollowUpAsync(As(author), followUp.Id, "Seal replaced");
        // Done twice (a retried request) is done once; a done follow-up is not cancelled.
        await app.Handovers.CompleteFollowUpAsync(As(author), followUp.Id, null);
        var closed = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.CancelFollowUpAsync(As(author), followUp.Id, null));
        Assert.Equal("followup_closed", closed.Key);
        await app.Handovers.ReopenFollowUpAsync(As(colleague), followUp.Id);

        var reloaded = (await app.LoadAsync(handover.Id)).FollowUps.Single();
        Assert.Equal(FollowUpStatus.Open, reloaded.Status);
        Assert.Equal(author.Id, reloaded.AssigneeId);
        Assert.Null(reloaded.CompletedUtc);
        var view = await app.Handovers.GetAsync(As(author), handover.Id);
        Assert.Equal(
            [AuditActions.FollowUpReassigned, AuditActions.FollowUpCompleted, AuditActions.FollowUpReopened],
            view!.Trail.Where(e => e.Action.StartsWith("followup.", StringComparison.Ordinal)).Select(e => e.Action));
    }

    [Fact]
    public async Task Only_a_draft_is_deleted_and_only_by_its_author()
    {
        var draft = await app.Handovers.CreateAsync(As(author), app.Form(team), submit: false);
        var other = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.DeleteDraftAsync(As(colleague), draft.Id));
        Assert.Equal("not_found", other.Key);
        await app.Handovers.DeleteDraftAsync(As(author), draft.Id);

        var submitted = await app.SubmittedAsync(author, team);
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.DeleteDraftAsync(As(author), submitted.Id));
        Assert.Equal("not_draft", error.Key);
    }

    [Fact]
    public async Task The_history_finds_finnish_words_in_any_case()
    {
        var form = app.Form(team, "Yövuoro: kylmähuoneen hälytys");
        form.Activities.Add(new ActivityForm { Text = "Ovi suljettu ÄKKIÄ" });
        await app.Handovers.CreateAsync(As(author), form, submit: true);
        await app.SubmittedAsync(author, team, "Day shift");

        var found = await app.Handovers.HistoryAsync(As(colleague), new HistoryQuery { Text = "KYLMÄHUONEEN äkkiä" });
        Assert.Equal("Yövuoro: kylmähuoneen hälytys", Assert.Single(found.Items).Title);
        var none = await app.Handovers.HistoryAsync(As(colleague), new HistoryQuery { Text = "kylmähuoneen yöllä" });
        Assert.Empty(none.Items);
    }

    [Fact]
    public async Task The_inbox_shows_what_waits_for_the_person()
    {
        var handover = await app.SubmittedAsync(author, team, assigneeId: colleague.Id);
        await app.Handovers.CreateAsync(As(colleague), app.Form(team, "My draft"), submit: false);

        var inbox = await app.Handovers.InboxAsync(As(colleague));
        Assert.Equal(handover.Id, Assert.Single(inbox.ToAcknowledge).Id);
        Assert.Equal("My draft", Assert.Single(inbox.Drafts).Title);
        Assert.Single(inbox.MyFollowUps);

        var authorInbox = await app.Handovers.InboxAsync(As(author));
        Assert.Empty(authorInbox.ToAcknowledge);
        Assert.Empty(authorInbox.Drafts);
    }

    [Fact]
    public async Task Changing_a_handover_needs_the_version_that_was_read()
    {
        var handover = await app.SubmittedAsync(author, team);
        var form = HandoverService.FormOf(await app.LoadAsync(handover.Id));
        await app.Handovers.UpdateAsync(As(author), handover.Id, handover.Version, form, submit: false);

        form.Summary = "Second change from an old page";
        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.UpdateAsync(As(author), handover.Id, handover.Version, form, false));
        Assert.Equal("conflict", error.Key);
    }

    [Fact]
    public async Task Acknowledging_a_handover_that_changed_after_it_was_read_is_refused()
    {
        var handover = await app.SubmittedAsync(author, team);
        var readVersion = handover.Version;
        var form = HandoverService.FormOf(await app.LoadAsync(handover.Id));
        form.Summary = "Important addition";
        await app.Handovers.UpdateAsync(As(author), handover.Id, readVersion, form, submit: false);

        var error = await Assert.ThrowsAsync<HandoverException>(() => app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, readVersion, null));
        Assert.Equal("conflict", error.Key);
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, readVersion + 1, null);
    }

    [Fact]
    public async Task Search_text_is_kept_in_step_with_amendments()
    {
        var handover = await app.SubmittedAsync(author, team);
        await app.Handovers.AcknowledgeAsync(As(colleague), handover.Id, null, null);
        await app.Handovers.AmendAsync(As(author), handover.Id, "Lisäys", "Huoltoyhtiön numero vaihtui");

        var found = await app.Handovers.HistoryAsync(As(colleague), new HistoryQuery { Text = "huoltoyhtiön" });
        Assert.Single(found.Items);
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(1, await db.Amendments.CountAsync());
    }
}
