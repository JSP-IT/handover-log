using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HandoverLog.Tests;

/// <summary>
/// Equipment Checkout in memory, in the shape of its suite equipment endpoints: a search and a problem report that
/// remembers the idempotency key. Records every request; a queued answer replaces the next default answer.
/// </summary>
public sealed class FakeEquipmentCheckout : HttpMessageHandler
{
    public const string Url = "http://equipment.example.test";
    public const string PalletJack = "5b0e8c52-3f4a-4c1e-9d2b-7a61f0c3e814";
    public const string Ladder = "8f7e6d5c-4b3a-4c2d-9e1f-0a9b8c7d6e5f";

    public sealed record Received(HttpMethod Method, Uri Url, string? Authorization, string? IdempotencyKey, string? Language, string Body);

    private readonly ConcurrentDictionary<string, string> reports = new(StringComparer.Ordinal);

    public ConcurrentQueue<Received> Requests { get; } = new();

    /// <summary>Answers for the next requests, in order; the default answers when empty.</summary>
    public ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> Answers { get; } = new();

    public void Answer(HttpStatusCode status, string? json = null) =>
        Answers.Enqueue(_ => Task.FromResult(Json(status, json)));

    /// <summary>The next request finds Equipment Checkout down.</summary>
    public void Down() => Answers.Enqueue(_ => throw new HttpRequestException("Connection refused (test)."));

    /// <summary>The next request gets no answer until the caller gives up.</summary>
    public void Hang() => Answers.Enqueue(async ct =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return Json(HttpStatusCode.OK, null);
    });

    public void Reset()
    {
        Requests.Clear();
        Answers.Clear();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
        Requests.Enqueue(new Received(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), Header("Idempotency-Key"),
            Header("Accept-Language"), body));
        if (Answers.TryDequeue(out var answer))
        {
            return await answer(cancellationToken);
        }

        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/api/suite/equipment")
        {
            return Json(HttpStatusCode.OK, """
                {"contract": 1, "app": "equipment-checkout", "items": [
                  {"id": "5b0e8c52-3f4a-4c1e-9d2b-7a61f0c3e814", "assetTag": "TL-012", "name": "Pallet jack", "category": "Tools",
                   "location": "Storage room", "status": "active", "availability": "available",
                   "url": "http://equipment.example.test/equipment/5b0e8c52-3f4a-4c1e-9d2b-7a61f0c3e814"},
                  {"id": "8f7e6d5c-4b3a-4c2d-9e1f-0a9b8c7d6e5f", "assetTag": "LD-003", "name": "Step ladder", "category": null,
                   "location": "", "status": "active", "availability": "on_loan", "url": "javascript:alert(1)"},
                  {"id": "not a valid id", "assetTag": "X-1", "name": "Left out", "status": "active", "availability": "available"}
                ]}
                """);
        }

        var parts = path.Split('/');
        if (request.Method == HttpMethod.Post && parts is ["", "api", "suite", "equipment", var item, "problems"])
        {
            var input = JsonNode.Parse(body)!;
            var key = Header("Idempotency-Key") ?? Guid.NewGuid().ToString();
            var id = reports.GetOrAdd(item + "|" + key, _ => Guid.NewGuid().ToString());
            var maintenance = (bool?)input["maintenance"] == true;
            var itemUrl = $"{Url}/equipment/{item}";
            return Json(HttpStatusCode.Created, new JsonObject
            {
                ["contract"] = 1,
                ["app"] = "equipment-checkout",
                ["problem"] = new JsonObject
                {
                    ["id"] = id,
                    ["kind"] = (string?)input["kind"],
                    ["reportedAt"] = "2027-03-22T06:00:00Z",
                    ["url"] = $"{itemUrl}#problem-{id}",
                    ["item"] = new JsonObject
                    {
                        ["id"] = item,
                        ["assetTag"] = item == PalletJack ? "TL-012" : "LD-003",
                        ["name"] = item == PalletJack ? "Pallet jack" : "Step ladder",
                        ["status"] = maintenance ? "maintenance" : "active",
                        ["availability"] = maintenance ? "maintenance" : "available",
                        ["url"] = itemUrl,
                    },
                },
                ["extra"] = "an app may add fields",
            }.ToJsonString());
        }

        return Json(HttpStatusCode.NotFound, """{"error": "not_found", "message": "Not found."}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string? json) =>
        new(status) { Content = new StringContent(json ?? "", Encoding.UTF8, "application/json") };
}

/// <summary>Sends to a handler without disposing it, so the HTTP client factory can rotate its handlers freely.</summary>
public sealed class ForwardingHandler(HttpMessageHandler target) : HttpMessageHandler
{
    private readonly HttpMessageInvoker invoker = new(target, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        invoker.SendAsync(request, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            invoker.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>The app with single sign-on (and passwords), SUITE_EQUIPMENT_URL, the fake provider and a fake Equipment Checkout.</summary>
public sealed class EquipmentFixture : IAsyncDisposable
{
    public FakeOidcProvider Provider { get; } = new();

    public FakeEquipmentCheckout Equipment { get; } = new();

    public AppFactory App { get; }

    public EquipmentFixture()
    {
        var settings = FakeOidcProvider.Settings(localLogin: true);
        settings["SUITE_EQUIPMENT_URL"] = FakeEquipmentCheckout.Url + "/";
        App = new AppFactory
        {
            Provider = Provider,
            Settings = settings,
            TestServices = services => services.AddHttpClient(EquipmentCheckout.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new ForwardingHandler(Equipment)),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Provider.Dispose();
        Equipment.Dispose();
    }
}

public sealed class EquipmentProblemTests : IClassFixture<EquipmentFixture>
{
    private readonly EquipmentFixture fixture;
    private readonly FakeOidcProvider provider;
    private readonly FakeEquipmentCheckout equipment;

    public EquipmentProblemTests(EquipmentFixture fixture)
    {
        this.fixture = fixture;
        provider = fixture.Provider;
        equipment = fixture.Equipment;
        equipment.Reset();
        provider.RefuseRefresh = false;
        provider.NextAccessToken = null;
    }

    private IServiceProvider Services => fixture.App.Services;

    private EquipmentProblemService Problems => Services.GetRequiredService<EquipmentProblemService>();

    private SuiteTokenStore Tokens => Services.GetRequiredService<SuiteTokenStore>();

    /// <summary>An access token like Keycloak's: Equipment Checkout is in the audience only when the person has a role there.</summary>
    private string AccessToken(bool equipmentRole = true) => provider.Sign(new Dictionary<string, object?>
    {
        ["sub"] = "sub-supervisor",
        ["azp"] = FakeOidcProvider.ClientId,
        ["aud"] = equipmentRole ? new[] { FakeOidcProvider.ClientId, EquipmentCheckout.App } : new[] { FakeOidcProvider.ClientId },
        ["jti"] = Guid.NewGuid().ToString(),
    });

    /// <summary>A signed-in person with a session whose tokens are in the store, as after single sign-on.</summary>
    private async Task<ClaimsPrincipal> SessionAsync(string email = "supervisor@example.com", string? accessToken = null, TimeSpan? lifetime = null,
        bool tokens = true)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == email);
        var principal = AccountService.Principal(user);
        if (tokens)
        {
            var now = TimeProvider.System.GetUtcNow();
            var session = Tokens.Add(user.Id, new SuiteTokenSet
            {
                AccessToken = accessToken ?? AccessToken(),
                AccessTokenExpiresAt = now + (lifetime ?? TimeSpan.FromMinutes(5)),
                RefreshToken = provider.IssueRefreshToken(),
                RefreshTokenExpiresAt = now.AddMinutes(30),
            });
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(SuiteTokenStore.SessionClaim, session));
        }
        return principal;
    }

    private async Task<Handover> HandoverAsync(HandoverStatus status)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        return await db.Handovers.AsNoTracking().Include(h => h.Team).Where(h => h.Status == status && !h.IsDemo).OrderBy(h => h.Id).FirstAsync();
    }

    private async Task<EquipmentProblem> StoredAsync(int id)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        return await db.EquipmentProblems.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    private async Task<EquipmentItem> PalletJackAsync(ClaimsPrincipal user)
    {
        var found = await Problems.SearchAsync(user, "TL");
        Assert.Equal(EquipmentState.Ok, found.State);
        equipment.Reset();
        return found.Items.Single(i => i.Id == FakeEquipmentCheckout.PalletJack);
    }

    private static EquipmentProblemForm Form(EquipmentItem item, bool takeOutOfUse = true) =>
        new(item, EquipmentProblemKind.Broken, "The lifting handle is loose.\nDo not use.", takeOutOfUse);

    [Fact]
    public async Task The_search_sends_the_persons_token_and_keeps_only_items_that_fit_the_contract()
    {
        var token = AccessToken();
        var user = await SessionAsync(accessToken: token);

        var result = await Problems.SearchAsync(user, "  pallet jack  ");

        Assert.Equal(EquipmentState.Ok, result.State);
        Assert.Equal(["TL-012", "LD-003"], result.Items.Select(i => i.AssetTag));
        var jack = result.Items[0];
        Assert.Equal(("Pallet jack", "Tools", "Storage room", "available"), (jack.Name, jack.Category, jack.Location, jack.Availability));
        Assert.Equal($"{FakeEquipmentCheckout.Url}/equipment/{FakeEquipmentCheckout.PalletJack}", jack.Url);
        Assert.Null(result.Items[1].Url);
        Assert.Null(result.Items[1].Category);

        var request = Assert.Single(equipment.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"{FakeEquipmentCheckout.Url}/api/suite/equipment?q=pallet%20jack&limit=20", request.Url.AbsoluteUri);
        Assert.Equal("Bearer " + token, request.Authorization);
        Assert.NotNull(request.Language);
    }

    [Fact]
    public async Task A_report_is_stored_sent_once_with_its_key_and_linked_also_on_an_acknowledged_handover()
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Acknowledged);

        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(EquipmentState.Linked, outcome.Result.State);
        var stored = await StoredAsync(outcome.Problem.Id);
        Assert.True(stored.IsLinked);
        Assert.Equal(("TL-012", "Pallet jack", "maintenance"), (stored.ItemTag, stored.ItemName, stored.ItemStatus));
        Assert.Equal($"{FakeEquipmentCheckout.Url}/equipment/{FakeEquipmentCheckout.PalletJack}", stored.ItemUrl);
        Assert.Equal($"{FakeEquipmentCheckout.Url}/equipment/{FakeEquipmentCheckout.PalletJack}#problem-{stored.ProblemRef}", stored.ProblemUrl);
        Assert.Null(stored.SendError);

        var request = Assert.Single(equipment.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"{FakeEquipmentCheckout.Url}/api/suite/equipment/{FakeEquipmentCheckout.PalletJack}/problems", request.Url.AbsoluteUri);
        Assert.Equal($"handover-log:equipment-problem:{stored.Uid}", request.IdempotencyKey);
        var body = JsonNode.Parse(request.Body)!;
        Assert.Equal("broken", (string?)body["kind"]);
        Assert.Equal("The lifting handle is loose.\nDo not use.", (string?)body["note"]);
        Assert.True((bool?)body["maintenance"]);
        Assert.Equal("handover-log", (string?)body["source"]!["app"]);
        Assert.Equal($"{FakeOidcProvider.PublicUrl}/handovers/{handover.Id}", (string?)body["source"]!["url"]);
        Assert.StartsWith(handover.Title + " ", (string?)body["source"]!["title"], StringComparison.Ordinal);
        Assert.Equal(stored.SourceTitle, (string?)body["source"]!["title"]);

        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(e => e.Action == AuditActions.EquipmentReported && e.Target == $"equipmentproblem:{stored.Id}");
        Assert.Equal((handover.Id, "TL-012 Pallet jack"), (audit.HandoverId, audit.Detail));
        var listed = await Problems.ListAsync(user.Actor(), handover.Id);
        Assert.Contains(listed!, p => p.Id == stored.Id && p.ReportedBy!.Email == "supervisor@example.com");
    }

    [Fact]
    public async Task When_equipment_checkout_is_down_the_problem_is_kept_and_trying_again_sends_the_same_report()
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Submitted);

        equipment.Down();
        var failed = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item, takeOutOfUse: false));

        Assert.Equal(EquipmentState.Unavailable, failed.Result.State);
        var kept = await StoredAsync(failed.Problem.Id);
        Assert.Equal(("unavailable", false), (kept.SendError, kept.IsLinked));

        var retried = await Problems.RetryAsync(user, user.Actor(), kept.Id);

        Assert.Equal(EquipmentState.Linked, retried.Result.State);
        var linked = await StoredAsync(kept.Id);
        Assert.True(linked.IsLinked);
        Assert.Null(linked.SendError);
        Assert.Equal("active", linked.ItemStatus);
        var requests = equipment.Requests.ToList();
        Assert.Equal(2, requests.Count);
        Assert.Equal(requests[0].IdempotencyKey, requests[1].IdempotencyKey);
        Assert.Equal(requests[0].Body, requests[1].Body);

        // A linked problem is not sent again.
        var again = await Problems.RetryAsync(user, user.Actor(), kept.Id);
        Assert.Equal(EquipmentState.Linked, again.Result.State);
        Assert.Equal(2, equipment.Requests.Count);
    }

    [Fact]
    public async Task An_answer_that_does_not_come_in_time_keeps_the_problem()
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Submitted);

        equipment.Hang();
        var started = TimeProvider.System.GetTimestamp();
        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(EquipmentState.Unavailable, outcome.Result.State);
        Assert.InRange(TimeProvider.System.GetElapsedTime(started), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(30));
        Assert.Equal("unavailable", (await StoredAsync(outcome.Problem.Id)).SendError);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, EquipmentState.SignIn, "sign_in")]
    [InlineData(HttpStatusCode.Unauthorized, false, EquipmentState.NoAccess, "no_access")]
    [InlineData(HttpStatusCode.Forbidden, true, EquipmentState.NoAccess, "no_access")]
    [InlineData(HttpStatusCode.NotFound, true, EquipmentState.Unsupported, "unsupported")]
    [InlineData(HttpStatusCode.InternalServerError, true, EquipmentState.Unavailable, "unavailable")]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, EquipmentState.Unavailable, "unavailable")]
    public async Task Refusals_tell_what_to_do_and_keep_the_problem(HttpStatusCode status, bool equipmentRole, EquipmentState expected, string reason)
    {
        var user = await SessionAsync(accessToken: AccessToken(equipmentRole));
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Submitted);

        equipment.Answer(status, """{"error": "some_error", "message": "Something."}""");
        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(expected, outcome.Result.State);
        var kept = await StoredAsync(outcome.Problem.Id);
        Assert.Equal((reason, false, null), (kept.SendError, kept.IsLinked, kept.SendErrorDetail));

        equipment.Answer(status);
        var search = await Problems.SearchAsync(user, "TL");
        Assert.Equal(expected, search.State);
        Assert.Empty(search.Items);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "validation", "The note is too long.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "idempotency_key_reused", "The key was used with other details.")]
    public async Task A_refused_report_shows_equipment_checkouts_own_message(HttpStatusCode status, string error, string message)
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Submitted);

        equipment.Answer(status, $$"""{"error": "{{error}}", "message": "{{message}}\n<b>", "issues": []}""");
        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(EquipmentState.Refused, outcome.Result.State);
        Assert.Equal(message + " <b>", outcome.Result.Detail);
        var kept = await StoredAsync(outcome.Problem.Id);
        Assert.Equal(("refused", message + " <b>"), (kept.SendError, kept.SendErrorDetail));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"contract": 2, "problem": {}}""")]
    [InlineData("""{"contract": 1, "problem": {"id": "p1", "url": "javascript:alert(1)", "item": {"id": "5b0e8c52-3f4a-4c1e-9d2b-7a61f0c3e814", "assetTag": "TL-012", "name": "Pallet jack", "status": "active"}}}""")]
    [InlineData("""{"contract": 1, "problem": {"id": "p1", "url": "http://equipment.example.test/x", "item": {"id": "another-item", "assetTag": "TL-012", "name": "Pallet jack", "status": "active"}}}""")]
    [InlineData("""{"contract": 1, "problem": {"id": "p 1", "url": "http://equipment.example.test/x", "item": {"id": "5b0e8c52-3f4a-4c1e-9d2b-7a61f0c3e814", "assetTag": "TL-012", "name": "Pallet jack", "status": "active"}}}""")]
    public async Task A_malformed_answer_is_not_trusted_and_the_problem_is_kept(string answer)
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Submitted);

        equipment.Answer(HttpStatusCode.Created, answer);
        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(EquipmentState.Unavailable, outcome.Result.State);
        var kept = await StoredAsync(outcome.Problem.Id);
        Assert.Equal(("unavailable", null, null), (kept.SendError, kept.ProblemUrl, kept.ProblemRef));

        equipment.Answer(HttpStatusCode.OK, answer.Replace("problem", "items", StringComparison.Ordinal));
        Assert.Equal(EquipmentState.Unavailable, (await Problems.SearchAsync(user, "TL")).State);
    }

    [Fact]
    public async Task An_expiring_token_is_refreshed_once_even_for_calls_at_the_same_time()
    {
        var fresh = AccessToken();
        provider.NextAccessToken = () => fresh;
        var user = await SessionAsync(lifetime: TimeSpan.FromSeconds(10));
        var before = provider.Refreshes;

        var results = await Task.WhenAll(Problems.SearchAsync(user, "a"), Problems.SearchAsync(user, "b"), Problems.SearchAsync(user, "c"));

        Assert.All(results, r => Assert.Equal(EquipmentState.Ok, r.State));
        Assert.Equal(before + 1, provider.Refreshes);
        Assert.All(equipment.Requests, r => Assert.Equal("Bearer " + fresh, r.Authorization));

        // The new token is used until it, too, is about to expire.
        await Problems.SearchAsync(user, "d");
        Assert.Equal(before + 1, provider.Refreshes);
    }

    [Fact]
    public async Task When_the_refresh_is_refused_the_person_is_asked_to_sign_in_again_and_nothing_is_sent()
    {
        provider.RefuseRefresh = true;
        var user = await SessionAsync(lifetime: TimeSpan.FromSeconds(10));
        var handover = await HandoverAsync(HandoverStatus.Submitted);
        var item = new EquipmentItem(FakeEquipmentCheckout.PalletJack, "TL-012", "Pallet jack", null, "", "active", "available", null);

        var search = await Problems.SearchAsync(user, "TL");
        var outcome = await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));

        Assert.Equal(EquipmentState.SignIn, search.State);
        Assert.Equal(EquipmentState.SignIn, outcome.Result.State);
        Assert.Equal("sign_in", (await StoredAsync(outcome.Problem.Id)).SendError);
        Assert.Empty(equipment.Requests);
    }

    [Fact]
    public async Task A_session_without_tokens_is_asked_to_sign_in_again()
    {
        var user = await SessionAsync(tokens: false);

        Assert.Equal(EquipmentState.SignIn, (await Problems.SearchAsync(user, "TL")).State);
        Assert.Empty(equipment.Requests);
    }

    [Fact]
    public async Task Reports_are_checked_before_anything_is_stored()
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var submitted = await HandoverAsync(HandoverStatus.Submitted);
        var draft = await HandoverAsync(HandoverStatus.Draft);
        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        var draftAuthor = await db.Users.AsNoTracking().SingleAsync(u => u.Id == draft.AuthorId);
        var count = await db.EquipmentProblems.CountAsync();

        async Task Refused(string key, ClaimsPrincipal who, int handoverId, EquipmentProblemForm form)
        {
            var e = await Assert.ThrowsAsync<HandoverException>(() => Problems.ReportAsync(who, who.Actor(), handoverId, form));
            Assert.Equal(key, e.Key);
        }

        await Refused("equipment_item", user, submitted.Id, new EquipmentProblemForm(null, EquipmentProblemKind.Broken, null, false));
        await Refused("equipment_item", user, submitted.Id, Form(item with { Id = "not valid" }));
        await Refused("equipment_kind", user, submitted.Id, Form(item) with { Kind = (EquipmentProblemKind)7 });
        await Refused("too_long", user, submitted.Id, Form(item) with { Note = new string('x', EquipmentProblem.NoteMaxLength + 1) });
        await Refused("not_found", user, 999_999, Form(item));
        await Refused("equipment_draft", await SessionAsync(draftAuthor.Email), draft.Id, Form(item));
        // A person who cannot open the handover cannot report on it.
        var outsider = await OutsiderAsync(submitted.TeamId);
        await Refused("not_found", await SessionAsync(outsider), submitted.Id, Form(item));
        Assert.Null(await Problems.ListAsync((await SessionAsync(outsider, tokens: false)).Actor(), submitted.Id));

        Assert.Equal(count, await db.EquipmentProblems.CountAsync());
        Assert.Empty(equipment.Requests);
    }

    private async Task<string> OutsiderAsync(int teamId)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
        return await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Employee && !u.IsDemo && u.IsActive && !db.TeamMembers.Any(m => m.UserId == u.Id && m.TeamId == teamId))
            .Select(u => u.Email).FirstAsync();
    }

    [Fact]
    public async Task Single_sign_on_keeps_the_tokens_on_the_server_for_the_session_and_signing_out_discards_them()
    {
        var token = AccessToken();
        provider.NextAccessToken = () => token;
        var before = Tokens.Count;

        var (client, callback) = await SingleSignOnTests.SignInAsync(fixture.App, provider,
            FakeOidcProvider.Person("sub-eq", "eq.person@example.com", "employee"), next: "/");

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(before + 1, Tokens.Count);
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("hl.auth=", StringComparison.Ordinal));
        Assert.DoesNotContain(token, cookie, StringComparison.Ordinal);
        var options = Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = options.TicketDataFormat.Unprotect(cookie["hl.auth=".Length..cookie.IndexOf(';', StringComparison.Ordinal)])!.Principal;
        Assert.NotNull(principal.FindFirst(SuiteTokenStore.SessionClaim));

        // The session's token reaches Equipment Checkout.
        Assert.Equal(EquipmentState.Ok, (await Problems.SearchAsync(principal, "TL")).State);
        Assert.Equal("Bearer " + token, Assert.Single(equipment.Requests).Authorization);

        // Changing the language keeps the session and its tokens; signing out discards them.
        var page = await client.GetStringAsync(new Uri("/history", UriKind.Relative));
        var antiforgery = SingleSignOnTests.Antiforgery().Match(page).Groups[1].Value;
        using (var language = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["language"] = "fi",
            ["returnUrl"] = "/history",
        }))
        {
            Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/language", UriKind.Relative), language)).StatusCode);
        }
        Assert.Equal(before + 1, Tokens.Count);
        page = await client.GetStringAsync(new Uri("/history", UriKind.Relative));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = SingleSignOnTests.Antiforgery().Match(page).Groups[1].Value });
        var signedOut = await client.PostAsync(new Uri("/logout", UriKind.Relative), form);
        Assert.Equal(HttpStatusCode.Redirect, signedOut.StatusCode);
        Assert.Equal(before, Tokens.Count);
    }

    [Fact]
    public async Task The_handover_page_offers_the_report_and_shows_the_problems()
    {
        var user = await SessionAsync();
        var item = await PalletJackAsync(user);
        var handover = await HandoverAsync(HandoverStatus.Acknowledged);
        await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item));
        equipment.Down();
        await Problems.ReportAsync(user, user.Actor(), handover.Id, Form(item) with { Kind = EquipmentProblemKind.Missing, Note = null });

        var client = await fixture.App.SignInAsync("supervisor@example.com");
        var text = await SingleSignOnTests.TextAsync(await client.GetAsync(new Uri($"/handovers/{handover.Id}", UriKind.Relative)));

        Assert.Contains("Equipment problems", text, StringComparison.Ordinal);
        Assert.Contains("Find an item", text, StringComparison.Ordinal);
        Assert.Contains("Take out of use in Equipment Checkout", text, StringComparison.Ordinal);
        Assert.Contains($"href=\"{FakeEquipmentCheckout.Url}/equipment/{FakeEquipmentCheckout.PalletJack}\"", text, StringComparison.Ordinal);
        Assert.Contains("Open the report in Equipment Checkout", text, StringComparison.Ordinal);
        Assert.Contains("Not reported yet", text, StringComparison.Ordinal);
        Assert.Contains("Try again", text, StringComparison.Ordinal);
        Assert.Contains("Equipment problem reported", text, StringComparison.Ordinal);
    }
}

/// <summary>Without SUITE_EQUIPMENT_URL the app works as before; problems stored earlier stay visible, read only.</summary>
public sealed class EquipmentProblemsOffTests(AppFactory factory) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task Without_the_setting_the_card_is_hidden_until_a_handover_has_problems_and_then_read_only()
    {
        var services = factory.Services;
        Assert.False(services.GetRequiredService<EquipmentProblemService>().Enabled);
        int handoverId;
        await using (var db = await services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync())
        {
            handoverId = await db.Handovers.Where(h => h.Status == HandoverStatus.Submitted).OrderBy(h => h.Id).Select(h => h.Id).FirstAsync();
        }
        var client = await factory.SignInAsync("supervisor@example.com");

        var plain = await client.GetStringAsync(new Uri($"/handovers/{handoverId}", UriKind.Relative));
        Assert.DoesNotContain("Equipment problems", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Find an item", plain, StringComparison.Ordinal);

        await using (var db = await services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync())
        {
            db.EquipmentProblems.Add(new EquipmentProblem
            {
                HandoverId = handoverId,
                Kind = EquipmentProblemKind.Missing,
                ItemId = FakeEquipmentCheckout.Ladder,
                ItemTag = "LD-003",
                ItemName = "Step ladder",
                SourceTitle = "Night shift 22.3.2027",
                CreatedUtc = DateTime.UtcNow,
                SendError = "unavailable",
            });
            await db.SaveChangesAsync();
        }
        var withProblem = await client.GetStringAsync(new Uri($"/handovers/{handoverId}", UriKind.Relative));
        Assert.Contains("Equipment problems", withProblem, StringComparison.Ordinal);
        Assert.Contains("LD-003 Step ladder", withProblem, StringComparison.Ordinal);
        Assert.DoesNotContain("Find an item", withProblem, StringComparison.Ordinal);
        Assert.DoesNotContain("Try again", withProblem, StringComparison.Ordinal);

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "1")], "test"));
        var e = await Assert.ThrowsAsync<HandoverException>(() => services.GetRequiredService<EquipmentProblemService>().ReportAsync(user, user.Actor(),
            handoverId, new EquipmentProblemForm(null, EquipmentProblemKind.Broken, null, false)));
        Assert.Equal("equipment_off", e.Key);
    }
}
