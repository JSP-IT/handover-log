using HandoverLog.Domain;
using HandoverLog.Handovers;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class PermissionTests : IAsyncLifetime
{
    private TestApp app = null!;
    private Team warehouse = null!;
    private Team reception = null!;
    private User author = null!;
    private User member = null!;
    private User outsider = null!;
    private User supervisor = null!;
    private User admin = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        warehouse = await app.TeamAsync("Warehouse");
        reception = await app.TeamAsync("Reception");
        author = await app.UserAsync("Author", UserRole.Employee, warehouse);
        member = await app.UserAsync("Member", UserRole.Employee, warehouse);
        outsider = await app.UserAsync("Outsider", UserRole.Employee, reception);
        supervisor = await app.UserAsync("Supervisor", UserRole.Supervisor);
        admin = await app.UserAsync("Admin", UserRole.Admin);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<HandoverException>(action)).Key;

    [Fact]
    public async Task People_see_only_their_own_teams_and_supervisors_see_every_team()
    {
        var handover = await app.SubmittedAsync(author, warehouse);

        Assert.Null(await app.Handovers.GetAsync(As(outsider), handover.Id));
        Assert.NotNull(await app.Handovers.GetAsync(As(member), handover.Id));
        Assert.NotNull(await app.Handovers.GetAsync(As(supervisor), handover.Id));
        Assert.Empty((await app.Handovers.HistoryAsync(As(outsider), new HistoryQuery())).Items);
        Assert.Single((await app.Handovers.HistoryAsync(As(supervisor), new HistoryQuery())).Items);
        Assert.Equal("not_found", await RefusedAsync(() => app.Handovers.AcknowledgeAsync(As(outsider), handover.Id, null, null)));
    }

    [Fact]
    public async Task Drafts_are_seen_only_by_their_author()
    {
        var draft = await app.Handovers.CreateAsync(As(author), app.Form(warehouse), submit: false);
        Assert.Null(await app.Handovers.GetAsync(As(member), draft.Id));
        Assert.Null(await app.Handovers.GetAsync(As(supervisor), draft.Id));
        Assert.NotNull(await app.Handovers.GetAsync(As(author), draft.Id));
    }

    [Fact]
    public async Task People_write_handovers_only_for_their_own_teams()
    {
        Assert.Equal("team", await RefusedAsync(() => app.Handovers.CreateAsync(As(outsider), app.Form(warehouse), submit: true)));
        var bySupervisor = await app.Handovers.CreateAsync(As(supervisor), app.Form(warehouse), submit: true);
        Assert.Equal(HandoverStatus.Submitted, bySupervisor.Status);
    }

    [Fact]
    public async Task Only_the_author_edits_and_nobody_acknowledges_their_own_handover()
    {
        var handover = await app.SubmittedAsync(author, warehouse);
        var form = HandoverService.FormOf(await app.LoadAsync(handover.Id));
        Assert.Equal("forbidden", await RefusedAsync(() => app.Handovers.UpdateAsync(As(member), handover.Id, handover.Version, form, false)));
        Assert.Equal("forbidden", await RefusedAsync(() => app.Handovers.UpdateAsync(As(supervisor), handover.Id, handover.Version, form, false)));
        Assert.Equal("acknowledge_own", await RefusedAsync(() => app.Handovers.AcknowledgeAsync(As(author), handover.Id, null, null)));
    }

    [Fact]
    public async Task With_a_recipient_only_the_recipient_or_a_supervisor_acknowledges()
    {
        var other = await app.UserAsync("Other", UserRole.Employee, warehouse);
        var form = app.Form(warehouse);
        form.RecipientId = member.Id;
        var handover = await app.Handovers.CreateAsync(As(author), form, submit: true);

        Assert.Equal("forbidden", await RefusedAsync(() => app.Handovers.AcknowledgeAsync(As(other), handover.Id, null, null)));
        await app.Handovers.AcknowledgeAsync(As(member), handover.Id, null, null);

        var second = await app.Handovers.CreateAsync(As(author), form, submit: true);
        await app.Handovers.AcknowledgeAsync(As(supervisor), second.Id, null, null);
    }

    [Fact]
    public async Task The_recipient_must_be_an_active_member_of_the_team()
    {
        var form = app.Form(warehouse);
        form.RecipientId = outsider.Id;
        Assert.Equal("recipient", await RefusedAsync(() => app.Handovers.CreateAsync(As(author), form, submit: true)));
    }

    [Fact]
    public async Task Follow_ups_go_only_to_people_of_the_team_or_supervisors()
    {
        Assert.Equal("assignee", await RefusedAsync(() => app.Handovers.CreateAsync(As(author), app.Form(warehouse, assigneeId: outsider.Id), true)));
        var handover = await app.SubmittedAsync(author, warehouse, assigneeId: supervisor.Id);
        var followUp = (await app.LoadAsync(handover.Id)).FollowUps.Single();
        Assert.Equal("not_found", await RefusedAsync(() => app.Handovers.CompleteFollowUpAsync(As(outsider), followUp.Id, null)));
        Assert.Equal("assignee", await RefusedAsync(() => app.Handovers.ReassignFollowUpAsync(As(member), followUp.Id, outsider.Id, null)));
    }

    [Fact]
    public async Task Only_the_author_or_a_supervisor_amends()
    {
        var handover = await app.SubmittedAsync(author, warehouse);
        await app.Handovers.AcknowledgeAsync(As(member), handover.Id, null, null);
        Assert.Equal("forbidden", await RefusedAsync(() => app.Handovers.AmendAsync(As(member), handover.Id, "Reason", "Text")));
        await app.Handovers.AmendAsync(As(supervisor), handover.Id, "Reason", "Text from the supervisor");
    }

    [Fact]
    public async Task An_integration_cannot_acknowledge_or_write_drafts()
    {
        var handover = await app.SubmittedAsync(author, warehouse);
        var integration = Actor.Integration("Checklists");
        Assert.Equal("acknowledge_person", await RefusedAsync(() => app.Handovers.AcknowledgeAsync(integration, handover.Id, null, null)));
        Assert.Equal("forbidden", await RefusedAsync(() => app.Handovers.CreateAsync(integration, app.Form(warehouse), submit: false)));
        var fromIntegration = await app.Handovers.CreateAsync(integration, app.Form(warehouse), submit: true);
        Assert.Null(fromIntegration.AuthorId);
        await app.Handovers.AcknowledgeAsync(As(member), fromIntegration.Id, null, null);
    }

    [Fact]
    public async Task Administration_needs_the_right_role()
    {
        var teamForm = new TeamForm { Name = "New team" };
        Assert.Equal("forbidden", await RefusedAsync(() => app.Admin.SaveTeamAsync(As(member), null, teamForm)));
        await app.Admin.SaveTeamAsync(As(supervisor), null, teamForm);

        var settings = new AdminService.SettingsForm { OrganizationName = "Example Ltd" };
        Assert.Equal("forbidden", await RefusedAsync(() => app.Admin.SaveSettingsAsync(As(supervisor), settings)));
        await app.Admin.SaveSettingsAsync(As(admin), settings);

        var user = new UserForm { Name = "New", Email = "new@example.com", Role = UserRole.Employee, Password = "long enough password" };
        Assert.Equal("forbidden", await RefusedAsync(() => app.Admin.SaveUserAsync(As(supervisor), null, user)));
        await app.Admin.SaveUserAsync(As(admin), null, user);
    }

    [Fact]
    public async Task The_last_administrator_cannot_be_removed_and_people_in_records_are_kept()
    {
        await app.SubmittedAsync(author, warehouse);
        Assert.Equal("self", await RefusedAsync(() => app.Admin.DeleteUserAsync(As(admin), admin.Id)));
        Assert.Equal("user_in_records", await RefusedAsync(() => app.Admin.DeleteUserAsync(As(admin), author.Id)));
        await app.Admin.DeleteUserAsync(As(admin), outsider.Id);
    }
}
