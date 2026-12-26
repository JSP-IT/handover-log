using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HandoverLog.Tests;

/// <summary>
/// Business Checklists and Employee Onboarding in memory, in the shape of their suite task endpoints: the targets, a
/// task that remembers the idempotency key, and the status of the tasks. Records every request; a queued answer
/// replaces the next default answer.
/// </summary>
public sealed class FakeTaskApps : HttpMessageHandler
{
    public const string ChecklistsUrl = "http://checklists.example.test";
    public const string OnboardingUrl = "http://onboarding.example.test";

    public sealed record Received(HttpMethod Method, Uri Url, string? Authorization, string? IdempotencyKey, string Body);

    private readonly ConcurrentDictionary<string, string> created = new(StringComparer.Ordinal);
    private int next = 980;

    public ConcurrentQueue<Received> Requests { get; } = new();

    public ConcurrentQueue<Func<HttpResponseMessage>> Answers { get; } = new();

    /// <summary>The status of the tasks by id: "open" when not set, and the time it was done.</summary>
    public ConcurrentDictionary<string, (string Status, string? DoneAt)> Statuses { get; } = new(StringComparer.Ordinal);

    public void Answer(HttpStatusCode status, string? json = null) => Answers.Enqueue(() => Json(status, json));

    /// <summary>The next request finds the app down.</summary>
    public void Down() => Answers.Enqueue(() => throw new HttpRequestException("Connection refused (test)."));

    public void Reset()
    {
        Requests.Clear();
        Answers.Clear();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
        Requests.Enqueue(new Received(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), Header("Idempotency-Key"), body));
        if (Answers.TryDequeue(out var answer))
        {
            return answer();
        }

        var checklists = request.RequestUri!.Host.StartsWith("checklists", StringComparison.Ordinal);
        var app = checklists ? "business-checklists" : "employee-onboarding";
        var path = request.RequestUri.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/api/suite/tasks/targets")
        {
            return Json(HttpStatusCode.OK, checklists
                ? """
                  {"contract": 1, "app": "business-checklists", "name": "Business Checklists", "targets": [
                    {"id": "new", "title": "New one-off checklist", "detail": "A checklist with the task as its only item"},
                    {"id": "not valid!", "title": "Left out"}
                  ]}
                  """
                : """
                  {"contract": 1, "app": "employee-onboarding", "name": "Employee Onboarding", "targets": [
                    {"id": "plan:7", "title": "Onboarding of Nina Newcomer", "detail": null}
                  ]}
                  """);
        }

        if (request.Method == HttpMethod.Post && path == "/api/suite/tasks")
        {
            var input = JsonNode.Parse(body)!;
            if ((string?)input["target"] is not ("new" or "plan:7"))
            {
                return Json(HttpStatusCode.NotFound, """{"error": "not_found", "message": "The target was not found."}""");
            }

            var key = Header("Idempotency-Key") ?? Guid.NewGuid().ToString();
            var repeat = created.ContainsKey(key);
            var id = created.GetOrAdd(key, _ => (checklists ? "checklist-" : "task-") + Interlocked.Increment(ref next).ToString(CultureInfo.InvariantCulture));
            return Json(repeat ? HttpStatusCode.OK : HttpStatusCode.Created, new JsonObject
            {
                ["contract"] = 1,
                ["app"] = app,
                ["task"] = new JsonObject
                {
                    ["id"] = id,
                    ["title"] = (string?)input["title"],
                    ["url"] = $"{(checklists ? ChecklistsUrl : OnboardingUrl)}/tasks/{id}",
                    ["assignee"] = (string?)input["assignee"],
                },
            }.ToJsonString());
        }

        if (request.Method == HttpMethod.Get && path == "/api/suite/tasks")
        {
            var ids = Uri.UnescapeDataString(request.RequestUri.Query["?ids=".Length..]).Split(',');
            var tasks = new JsonArray();
            foreach (var id in ids.Where(created.Values.Contains))
            {
                var (status, doneAt) = Statuses.TryGetValue(id, out var s) ? s : ("open", null);
                tasks.Add(new JsonObject { ["id"] = id, ["title"] = "Task", ["url"] = $"{ChecklistsUrl}/tasks/{id}", ["status"] = status, ["doneAt"] = doneAt });
            }
            return Json(HttpStatusCode.OK, new JsonObject { ["contract"] = 1, ["app"] = app, ["tasks"] = tasks }.ToJsonString());
        }

        return Json(HttpStatusCode.NotFound, """{"error": "not_found", "message": "Not found."}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string? json) =>
        new(status) { Content = new StringContent(json ?? "", Encoding.UTF8, "application/json") };
}

/// <summary>The app with single sign-on (and passwords), SUITE_TASK_URLS, the fake provider and the fake apps.</summary>
public sealed class TaskFixture : IAsyncDisposable
{
    public FakeOidcProvider Provider { get; } = new();

    public FakeTaskApps Apps { get; } = new();

    public AppFactory App { get; }

    public TaskFixture()
    {
        var settings = FakeOidcProvider.Settings(localLogin: true);
        settings["SUITE_TASK_URLS"] = $"{FakeTaskApps.ChecklistsUrl}/, {FakeTaskApps.OnboardingUrl}";
        App = new AppFactory
        {
            Provider = Provider,
            Settings = settings,
            TestServices = services => services.AddHttpClient(SuiteTaskClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new ForwardingHandler(Apps)),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Provider.Dispose();
        Apps.Dispose();
    }
}

public sealed class FollowUpTaskTests : IClassFixture<TaskFixture>
{
    private const string Checklists = "business-checklists";
    private readonly TaskFixture fixture;
    private readonly FakeOidcProvider provider;
    private readonly FakeTaskApps apps;

    public FollowUpTaskTests(TaskFixture fixture)
    {
        this.fixture = fixture;
        provider = fixture.Provider;
        apps = fixture.Apps;
        apps.Reset();
        provider.RefuseRefresh = false;
        provider.NextAccessToken = null;
    }

    private IServiceProvider Services => fixture.App.Services;

    private FollowUpTaskService Tasks => Services.GetRequiredService<FollowUpTaskService>();

    private IDbContextFactory<HandoverDbContext> Db => Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>();

    /// <summary>An access token like Keycloak's: an app is in the audience only when the person has a role there.</summary>
    private string AccessToken(bool roles = true) => provider.Sign(new Dictionary<string, object?>
    {
        ["sub"] = "sub-supervisor",
        ["azp"] = FakeOidcProvider.ClientId,
        ["aud"] = roles ? new[] { FakeOidcProvider.ClientId, Checklists, "employee-onboarding" } : new[] { FakeOidcProvider.ClientId },
        ["jti"] = Guid.NewGuid().ToString(),
    });

    /// <summary>A signed-in person with a session whose tokens are in the store, as after single sign-on.</summary>
    private async Task<ClaimsPrincipal> SessionAsync(string? accessToken = null, bool tokens = true)
    {
        await using var db = await Db.CreateDbContextAsync();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "supervisor@example.com");
        var principal = AccountService.Principal(user);
        if (tokens)
        {
            var now = TimeProvider.System.GetUtcNow();
            var session = Services.GetRequiredService<SuiteTokenStore>().Add(user.Id, new SuiteTokenSet
            {
                AccessToken = accessToken ?? AccessToken(),
                AccessTokenExpiresAt = now.AddMinutes(5),
                RefreshToken = provider.IssueRefreshToken(),
                RefreshTokenExpiresAt = now.AddMinutes(30),
            });
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(SuiteTokenStore.SessionClaim, session));
        }
        return principal;
    }

    /// <summary>A new open follow-up of a submitted handover, given to the employee, due in a week.</summary>
    private async Task<FollowUp> FollowUpAsync(string title = "Order new safety gloves")
    {
        await using var db = await Db.CreateDbContextAsync();
        var handover = await db.Handovers.Where(h => h.Status == HandoverStatus.Submitted && !h.IsDemo).OrderBy(h => h.Id).FirstAsync();
        var employee = await db.Users.SingleAsync(u => u.Email == "employee@example.com");
        var followUp = new FollowUp
        {
            HandoverId = handover.Id,
            SortOrder = 99,
            Title = title,
            Detail = "Size M and L.",
            AssigneeId = employee.Id,
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        db.FollowUps.Add(followUp);
        await db.SaveChangesAsync();
        return followUp;
    }

    private async Task<FollowUp> StoredAsync(int id)
    {
        await using var db = await Db.CreateDbContextAsync();
        return await db.FollowUps.AsNoTracking().Include(f => f.Tasks).SingleAsync(f => f.Id == id);
    }

    private async Task<(ClaimsPrincipal User, FollowUp FollowUp)> SentAsync(string title = "Order new safety gloves")
    {
        var user = await SessionAsync();
        var followUp = await FollowUpAsync(title);
        var outcome = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");
        Assert.Equal(TaskCallState.Ok, outcome.State);
        apps.Reset();
        return (user, followUp);
    }

    [Fact]
    public async Task The_targets_of_every_app_are_asked_with_the_persons_token_and_checked()
    {
        var token = AccessToken();
        var user = await SessionAsync(token);

        var targets = await Tasks.TargetsAsync(user);

        Assert.False(targets.SignIn);
        Assert.Equal(["Business Checklists", "Employee Onboarding"], targets.Sources.Select(s => s.Name));
        var checklists = targets.Sources[0];
        Assert.Equal(Checklists, checklists.App);
        Assert.Equal(TaskCallState.Ok, checklists.State);
        var target = Assert.Single(checklists.Targets);
        Assert.Equal(("new", "New one-off checklist", "A checklist with the task as its only item"), (target.Id, target.Title, target.Detail));
        Assert.Equal(("plan:7", ""), (targets.Sources[1].Targets.Single().Id, targets.Sources[1].Targets.Single().Detail));
        Assert.Equal(2, apps.Requests.Count);
        Assert.All(apps.Requests, r => Assert.Equal("Bearer " + token, r.Authorization));
    }

    [Fact]
    public async Task A_follow_up_is_sent_with_its_text_person_due_date_key_and_link_and_the_link_is_kept()
    {
        var user = await SessionAsync();
        var followUp = await FollowUpAsync();

        var outcome = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");

        Assert.Equal(TaskCallState.Ok, outcome.State);
        var request = apps.Requests.Last();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"{FakeTaskApps.ChecklistsUrl}/api/suite/tasks", request.Url.AbsoluteUri);
        Assert.Equal($"handover-log:followup:{followUp.Id}:business-checklists", request.IdempotencyKey);
        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal("new", (string?)body["target"]);
        Assert.Equal("Order new safety gloves", (string?)body["title"]);
        Assert.Equal("Size M and L.", (string?)body["detail"]);
        Assert.Equal(followUp.DueDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), (string?)body["due"]);
        Assert.Equal("employee@example.com", (string?)body["assignee"]);
        Assert.Equal("handover-log", (string?)body["source"]!["app"]);
        Assert.Equal($"{FakeOidcProvider.PublicUrl}/handovers/{followUp.HandoverId}", (string?)body["source"]!["url"]);

        var task = Assert.Single((await StoredAsync(followUp.Id)).Tasks);
        Assert.Equal((Checklists, "Business Checklists", "Order new safety gloves"), (task.App, task.AppName, task.Title));
        Assert.StartsWith("checklist-", task.TaskId, StringComparison.Ordinal);
        Assert.Equal($"{FakeTaskApps.ChecklistsUrl}/tasks/{task.TaskId}", task.TaskUrl);
        Assert.Null(task.Status);
        Assert.Equal(FollowUpStatus.Open, (await StoredAsync(followUp.Id)).Status);

        await using var db = await Db.CreateDbContextAsync();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(e => e.Action == AuditActions.FollowUpSentAsTask && e.Target == $"followup:{followUp.Id}");
        Assert.Equal("Business Checklists: Order new safety gloves", audit.Detail);
    }

    [Fact]
    public async Task Sending_again_to_the_same_app_gives_the_same_task_and_another_app_gets_its_own()
    {
        var (user, followUp) = await SentAsync();
        var first = Assert.Single((await StoredAsync(followUp.Id)).Tasks);

        var again = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");
        var onboarding = await Tasks.SendAsync(user, user.Actor(), followUp.Id, "employee-onboarding", "plan:7");

        Assert.Equal(TaskCallState.Ok, again.State);
        Assert.Equal(TaskCallState.Ok, onboarding.State);
        var tasks = (await StoredAsync(followUp.Id)).Tasks.OrderBy(t => t.App, StringComparer.Ordinal).ToList();
        Assert.Equal(2, tasks.Count);
        Assert.Equal((first.Id, first.TaskId, first.SentUtc), (tasks[0].Id, tasks[0].TaskId, tasks[0].SentUtc));
        Assert.Equal(("Employee Onboarding", $"handover-log:followup:{followUp.Id}:employee-onboarding"),
            (tasks[1].AppName, apps.Requests.Last().IdempotencyKey));
        await using var db = await Db.CreateDbContextAsync();
        Assert.Equal(2, await db.AuditEntries.CountAsync(e => e.Action == AuditActions.FollowUpSentAsTask && e.Target == $"followup:{followUp.Id}"));
    }

    [Fact]
    public async Task When_the_other_app_is_down_nothing_is_stored_and_the_follow_up_stays_as_it_was()
    {
        var user = await SessionAsync();
        await Tasks.TargetsAsync(user);
        var followUp = await FollowUpAsync();

        apps.Down();
        var outcome = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");

        Assert.Equal(TaskCallState.Unavailable, outcome.State);
        var stored = await StoredAsync(followUp.Id);
        Assert.Empty(stored.Tasks);
        Assert.Equal((FollowUpStatus.Open, followUp.Version), (stored.Status, stored.Version));

        // Trying again works.
        Assert.Equal(TaskCallState.Ok, (await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new")).State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, "unauthorized", TaskCallState.SignIn)]
    [InlineData(HttpStatusCode.Unauthorized, false, "unauthorized", TaskCallState.NoAccess)]
    [InlineData(HttpStatusCode.Forbidden, true, "forbidden", TaskCallState.NoAccess)]
    [InlineData(HttpStatusCode.NotFound, true, "not_found", TaskCallState.NotFound)]
    [InlineData(HttpStatusCode.NotFound, true, null, TaskCallState.Unsupported)]
    [InlineData(HttpStatusCode.MethodNotAllowed, true, null, TaskCallState.Unsupported)]
    [InlineData(HttpStatusCode.InternalServerError, true, "internal", TaskCallState.Unavailable)]
    public async Task Refusals_tell_what_happened_and_store_nothing(HttpStatusCode status, bool roles, string? error, TaskCallState expected)
    {
        var user = await SessionAsync(AccessToken(roles));
        await Tasks.TargetsAsync(await SessionAsync());
        var followUp = await FollowUpAsync();

        apps.Answer(status, error is null ? "<html>Not here</html>" : $$"""{"error": "{{error}}", "message": "Something."}""");
        var outcome = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");

        Assert.Equal(expected, outcome.State);
        Assert.Empty((await StoredAsync(followUp.Id)).Tasks);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"contract": 2, "app": "business-checklists", "task": {"id": "checklist-1"}}""")]
    [InlineData("""{"contract": 1, "app": "another-app", "task": {"id": "checklist-1"}}""")]
    [InlineData("""{"contract": 1, "app": "business-checklists", "task": {"id": "not valid!"}}""")]
    public async Task A_malformed_answer_is_not_trusted(string answer)
    {
        var user = await SessionAsync();
        await Tasks.TargetsAsync(user);
        var followUp = await FollowUpAsync();

        apps.Answer(HttpStatusCode.Created, answer);
        var outcome = await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new");

        Assert.Equal(TaskCallState.Unavailable, outcome.State);
        Assert.Empty((await StoredAsync(followUp.Id)).Tasks);
    }

    [Fact]
    public void A_task_link_that_is_not_http_is_dropped_and_targets_are_checked()
    {
        using var task = JsonDocument.Parse("""{"contract": 1, "app": "business-checklists", "task": {"id": 981, "url": "javascript:alert(1)", "title": "A\nB"}}""");
        Assert.Equal(new CreatedTask("981", null, "A B"), SuiteTaskClient.ParseTask(task.RootElement, Checklists));

        using var statuses = JsonDocument.Parse("""
            {"contract": 1, "app": "business-checklists", "tasks": [
              {"id": "a", "status": "done", "doneAt": "2027-03-22T08:00:00.5+02:00"},
              {"id": "b", "status": "open", "doneAt": "2027-03-22T08:00:00Z"},
              {"id": "c", "status": "lost"},
              {"id": "d", "status": "done", "doneAt": "yesterday"}
            ]}
            """);
        var parsed = SuiteTaskClient.ParseStatuses(statuses.RootElement, Checklists)!;
        Assert.Equal(["a", "b", "d"], parsed.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new DateTime(2027, 3, 22, 6, 0, 0, 500, DateTimeKind.Utc), parsed["a"].DoneUtc);
        Assert.Null(parsed["b"].DoneUtc);
        Assert.Equal(("done", (DateTime?)null), (parsed["d"].Status, parsed["d"].DoneUtc));
        Assert.Null(SuiteTaskClient.ParseStatuses(statuses.RootElement, "employee-onboarding"));
    }

    [Fact]
    public async Task A_session_without_tokens_is_asked_to_sign_in_again()
    {
        var user = await SessionAsync(tokens: false);
        var followUp = await FollowUpAsync();

        Assert.True((await Tasks.TargetsAsync(user)).SignIn);
        Assert.Equal(TaskCallState.SignIn, (await Tasks.SendAsync(user, user.Actor(), followUp.Id, Checklists, "new")).State);
        Assert.Empty(apps.Requests);
    }

    [Fact]
    public async Task Only_open_follow_ups_that_the_person_may_work_on_can_be_sent()
    {
        var user = await SessionAsync();
        var followUp = await FollowUpAsync();
        await Services.GetRequiredService<HandoverService>().CancelFollowUpAsync(user.Actor(), followUp.Id, null);

        async Task Refused(string key, int id, string app = Checklists, string target = "new")
        {
            var e = await Assert.ThrowsAsync<HandoverException>(() => Tasks.SendAsync(user, user.Actor(), id, app, target));
            Assert.Equal(key, e.Key);
        }

        await Refused("followup_closed", followUp.Id);
        await Refused("not_found", 999_999);
        await Refused("task_target", followUp.Id, "Not An App");
        await Refused("task_target", followUp.Id, Checklists, "not valid!");
        Assert.Empty(apps.Requests);
    }

    [Fact]
    public async Task A_done_task_marks_the_follow_up_done_once_and_reopening_keeps_it_open()
    {
        var (user, followUp) = await SentAsync();
        var task = Assert.Single((await StoredAsync(followUp.Id)).Tasks);
        var doneAt = DateTime.UtcNow.AddMinutes(-5);
        apps.Statuses[task.TaskId] = ("done", doneAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

        Assert.Equal(1, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));

        var request = Assert.Single(apps.Requests);
        Assert.Equal($"{FakeTaskApps.ChecklistsUrl}/api/suite/tasks?ids={task.TaskId}", request.Url.AbsoluteUri);
        var done = await StoredAsync(followUp.Id);
        Assert.Equal(FollowUpStatus.Done, done.Status);
        Assert.Null(done.CompletedById);
        Assert.Equal(doneAt.ToString("s", CultureInfo.InvariantCulture), done.CompletedUtc!.Value.ToString("s", CultureInfo.InvariantCulture));
        var stored = Assert.Single(done.Tasks);
        Assert.Equal((FollowUpTask.Done, true), (stored.Status, stored.DoneApplied));
        await using (var db = await Db.CreateDbContextAsync())
        {
            var audit = await db.AuditEntries.AsNoTracking().SingleAsync(e => e.Action == AuditActions.FollowUpCompleted && e.Target == $"followup:{followUp.Id}");
            Assert.Equal("Business Checklists", audit.ActorName);
        }

        // A person who opens it again keeps it open: the task is not asked about again.
        await Services.GetRequiredService<HandoverService>().ReopenFollowUpAsync(user.Actor(), followUp.Id);
        apps.Reset();
        Assert.Equal(0, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        Assert.Empty(apps.Requests);
        Assert.Equal(FollowUpStatus.Open, (await StoredAsync(followUp.Id)).Status);
    }

    [Fact]
    public async Task The_status_is_asked_at_most_once_a_minute_and_a_cancelled_task_only_shows_its_status()
    {
        var (user, followUp) = await SentAsync();
        var task = Assert.Single((await StoredAsync(followUp.Id)).Tasks);

        Assert.Equal(1, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        Assert.Equal(FollowUpTask.Open, Assert.Single((await StoredAsync(followUp.Id)).Tasks).Status);
        apps.Statuses[task.TaskId] = ("cancelled", null);
        Assert.Equal(0, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        Assert.Single(apps.Requests);

        await using (var db = await Db.CreateDbContextAsync())
        {
            await db.FollowUpTasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.StatusCheckedUtc, DateTime.UtcNow.AddMinutes(-2)));
        }
        Assert.Equal(1, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        var stored = await StoredAsync(followUp.Id);
        Assert.Equal((FollowUpStatus.Open, FollowUpTask.Cancelled), (stored.Status, stored.Tasks.Single().Status));
    }

    [Fact]
    public async Task When_the_app_is_down_or_no_longer_shows_the_task_the_status_stays_as_it_was()
    {
        var (user, followUp) = await SentAsync();
        var task = Assert.Single((await StoredAsync(followUp.Id)).Tasks);

        apps.Down();
        Assert.Equal(0, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        var stored = await StoredAsync(followUp.Id);
        Assert.Null(stored.Tasks.Single().Status);
        Assert.NotNull(stored.Tasks.Single().StatusCheckedUtc);
        Assert.Equal(FollowUpStatus.Open, stored.Status);

        await using (var db = await Db.CreateDbContextAsync())
        {
            await db.FollowUpTasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.StatusCheckedUtc, DateTime.UtcNow.AddMinutes(-2)));
        }
        apps.Answer(HttpStatusCode.OK, """{"contract": 1, "app": "business-checklists", "tasks": []}""");
        Assert.Equal(0, await Tasks.RefreshAsync(user, user.Actor(), [followUp.Id]));
        Assert.Null((await StoredAsync(followUp.Id)).Tasks.Single().Status);
    }

    [Fact]
    public async Task The_handover_page_offers_sending_and_shows_the_sent_task()
    {
        var (_, followUp) = await SentAsync("Fix the loading dock door");
        var task = Assert.Single((await StoredAsync(followUp.Id)).Tasks);

        var client = await fixture.App.SignInAsync("supervisor@example.com");
        var text = await SingleSignOnTests.TextAsync(await client.GetAsync(new Uri($"/handovers/{followUp.HandoverId}", UriKind.Relative)));

        Assert.Contains("Send as a task", text, StringComparison.Ordinal);
        Assert.Contains("Sent as a task to Business Checklists: Fix the loading dock door", text, StringComparison.Ordinal);
        Assert.Contains($"href=\"{FakeTaskApps.ChecklistsUrl}/tasks/{task.TaskId}\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_other_apps_have_their_Finnish_names_in_Finnish()
    {
        var (_, followUp) = await SentAsync("Korjaa lastauslaiturin ovi");
        await using var db = await Db.CreateDbContextAsync();
        var supervisor = db.Users.Where(u => u.Email == "supervisor@example.com");
        await supervisor.ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, "fi"));
        try
        {
            var client = await fixture.App.SignInAsync("supervisor@example.com");
            var text = await SingleSignOnTests.TextAsync(await client.GetAsync(new Uri($"/handovers/{followUp.HandoverId}", UriKind.Relative)));

            // The name comes from the app's id, also when it was saved in English.
            Assert.Contains("Lähetetty tehtäväksi sovellukseen Tarkistuslistat: Korjaa lastauslaiturin ovi", text, StringComparison.Ordinal);
            Assert.Contains("Tarkistuslistat: Korjaa lastauslaiturin ovi", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Business Checklists", text, StringComparison.Ordinal);
        }
        finally
        {
            await supervisor.ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, "en"));
        }
        Assert.Equal("Tarkistuslistat", SuiteApps.Saved("Business Checklists", "fi"));
        Assert.Equal("Maija Meikäläinen", SuiteApps.Saved("Maija Meikäläinen", "fi"));
    }

    [Fact]
    public async Task The_export_keeps_the_links_and_the_import_checks_them()
    {
        var (_, followUp) = await SentAsync("Check the forklift battery");

        await using var db = await Db.CreateDbContextAsync();
        var document = await SuiteExportData.ExportAsync(db, DateTimeOffset.UtcNow);
        var exported = document.Data.Handovers.SelectMany(h => h.FollowUps).Single(f => f.Id == followUp.Id);
        var task = Assert.Single(exported.Tasks!);
        Assert.Equal((Checklists, "Business Checklists", "Check the forklift battery"), (task.App, task.AppName, task.Title));
        Assert.NotNull(task.SentBy);
        SuiteExportData.Validate(document.Users, document.Data);

        var broken = document.Data with
        {
            Handovers = [.. document.Data.Handovers.Select(h => h with
            {
                FollowUps = [.. h.FollowUps.Select(f => f.Id == followUp.Id ? f with { Tasks = [task with { Status = "lost" }] } : f)],
            })],
        };
        var e = Assert.Throws<InvalidDocumentException>(() => SuiteExportData.Validate(document.Users, broken));
        Assert.Contains("status must be open, done or cancelled", e.Message, StringComparison.Ordinal);
    }
}

/// <summary>Without SUITE_TASK_URLS the follow-ups work as before and nothing offers sending.</summary>
public sealed class FollowUpTasksOffTests(AppFactory factory) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Without_the_setting_sending_is_hidden_and_refused()
    {
        var services = factory.Services;
        var tasks = services.GetRequiredService<FollowUpTaskService>();
        Assert.False(tasks.Enabled);
        int handoverId;
        int followUpId;
        await using (var db = await services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync())
        {
            var followUp = await db.FollowUps.Where(f => f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft && !f.Handover.IsDemo)
                .OrderBy(f => f.Id).FirstAsync();
            (handoverId, followUpId) = (followUp.HandoverId, followUp.Id);
        }

        var client = await factory.SignInAsync("supervisor@example.com");
        var page = await client.GetStringAsync(new Uri($"/handovers/{handoverId}", UriKind.Relative));
        Assert.Contains("Reassign", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Send as a task", page, StringComparison.Ordinal);

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "test"));
        var e = await Assert.ThrowsAsync<HandoverException>(() => tasks.SendAsync(user, user.Actor(), followUpId, "business-checklists", "new"));
        Assert.Equal("tasks_off", e.Key);
        Assert.Equal(0, await tasks.RefreshAsync(user, user.Actor(), [followUpId]));
        Assert.False((await tasks.TargetsAsync(user)).SignIn);
    }
}
