using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HandoverLog.Tests;

/// <summary>The running application with the sample data, an API key of each kind and a webhook receiver in memory.</summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public FakeWebhookReceiver Receiver { get; } = new();

    public AppFactory App { get; }

    public string ReadKey { get; private set; } = "";

    public string WriteKey { get; private set; } = "";

    public string RevokedKey { get; private set; } = "";

    public ApiFixture() => App = new AppFactory
    {
        Settings = new Dictionary<string, string> { ["PUBLIC_URL"] = "https://handovers.example.com" },
        TestServices = services => services.AddHttpClient(WebhookDispatcher.ClientName).ConfigurePrimaryHttpMessageHandler(() => Receiver),
    };

    public IDbContextFactory<HandoverDbContext> Db => App.Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>();

    public async ValueTask InitializeAsync()
    {
        var integrations = App.Services.GetRequiredService<IntegrationService>();
        User admin;
        await using (var db = await Db.CreateDbContextAsync())
        {
            admin = await db.Users.SingleAsync(u => u.Email == "admin@example.com");
        }
        ReadKey = (await integrations.CreateKeyAsync(Actor.For(admin), "Calendar", ApiScopes.Read)).Secret;
        WriteKey = (await integrations.CreateKeyAsync(Actor.For(admin), "Checklists", ApiScopes.Read | ApiScopes.Write)).Secret;
        var (revoked, secret) = await integrations.CreateKeyAsync(Actor.For(admin), "Old", ApiScopes.Read | ApiScopes.Write);
        await integrations.RevokeKeyAsync(Actor.For(admin), revoked.Id);
        RevokedKey = secret;
    }

    public async ValueTask DisposeAsync() => await App.DisposeAsync();
}

public sealed class ApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private readonly AppFactory app = fixture.App;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? key, object? body = null, string? idempotencyKey = null,
        string? language = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        if (body is not null)
        {
            request.Content = new StringContent(body is string text ? text : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (language is not null)
        {
            request.Headers.Add("Accept-Language", language);
        }
        return await app.Client().SendAsync(request);
    }

    private Task<HttpResponseMessage> GetAsync(string path, string? key = null) => SendAsync(HttpMethod.Get, path, key ?? fixture.ReadKey);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<string> TeamIdAsync(string name)
    {
        var teams = await JsonAsync(await GetAsync("/api/v1/teams"));
        return teams.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("name").GetString() == name).GetProperty("id").GetString()!;
    }

    private static object NewHandover(string team, string title, DateTime end) => new
    {
        team,
        title,
        shiftStart = end.AddHours(-8).ToString("O"),
        shiftEnd = end.ToString("O"),
        priority = "high",
        summary = "Two items were not done.",
        sections = new object[]
        {
            new { title = "Closing round", kind = "checklist", items = new[] { new { label = "Doors locked", @checked = true }, new { label = "Alarm armed", @checked = false } } },
            new { title = "Notes", text = "Dock 2 is blocked." },
        },
        activities = new[] { new { text = "Round walked", done = true } },
        followUps = new[] { new { title = "Arm the alarm", dueDate = DateOnly.FromDateTime(end).AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), priority = "urgent" } },
        source = new { app = "business-checklists", title = "Checklists", url = "https://checklists.example.com/runs/7" },
        unknownField = 1,
    };

    [Fact]
    public async Task Callers_need_a_valid_key_and_get_json_errors_in_their_language()
    {
        var missing = await SendAsync(HttpMethod.Get, "/api/v1/teams", null, language: "fi");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());
        var error = await JsonAsync(missing);
        Assert.Equal("unauthorized", error.GetProperty("error").GetString());
        Assert.StartsWith("Tunnistaudu", error.GetProperty("message").GetString(), StringComparison.Ordinal);

        foreach (var key in new[] { "hlk_not-a-key", fixture.RevokedKey, "eyJhbGciOiJub25lIn0.e30." })
        {
            var refused = await GetAsync("/api/v1/teams", key);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal("invalid_token", (await JsonAsync(refused)).GetProperty("error").GetString());
        }

        var readOnly = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.ReadKey, new { });
        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        Assert.Equal("insufficient_scope", (await JsonAsync(readOnly)).GetProperty("error").GetString());

        var unknown = await GetAsync("/api/v1/nothing-here");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("not_found", (await JsonAsync(unknown)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/handovers/{Guid.NewGuid()}")).StatusCode);

        // The key's use is recorded.
        await using var db = await fixture.Db.CreateDbContextAsync();
        Assert.NotNull((await db.ApiKeys.SingleAsync(k => k.Name == "Calendar")).LastUsedUtc);
    }

    [Fact]
    public async Task The_openapi_document_describes_every_endpoint()
    {
        var response = await SendAsync(HttpMethod.Get, "/api/v1/openapi.json", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await JsonAsync(response);
        Assert.StartsWith("3.1", document.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        var paths = document.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(["/api/v1/openapi.json", "/api/v1/teams", "/api/v1/templates", "/api/v1/handovers", "/api/v1/handovers/{id}", "/api/v1/follow-ups",
            "/api/v1/follow-ups/{id}/complete", "/api/v1/calendar"], paths);
        Assert.True(document.GetProperty("webhooks").TryGetProperty("handoverEvent", out _));

        // Every path of the document is served (and nothing else under /api/v1).
        var endpoints = app.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(s => s.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith("/api/v1/", StringComparison.Ordinal) && !p.Contains("**", StringComparison.Ordinal))
            .Select(p => p.Replace("{id:guid}", "{id}", StringComparison.Ordinal)).Distinct().Order().ToList();
        Assert.Equal(paths.Order(), endpoints);
    }

    [Fact]
    public async Task Teams_templates_and_handovers_are_read_in_pages_without_names_of_people()
    {
        var teams = await JsonAsync(await GetAsync("/api/v1/teams"));
        Assert.Equal(["Facilities", "Reception", "Warehouse"], teams.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(JsonValueKind.Null, teams.GetProperty("nextCursor").ValueKind);
        var warehouse = teams.GetProperty("items")[2];
        Assert.Equal(("Europe/Helsinki", 3), (warehouse.GetProperty("timeZone").GetString(), warehouse.GetProperty("workAreas").GetArrayLength()));
        var templates = await JsonAsync(await GetAsync("/api/v1/templates"));
        Assert.Equal(2, templates.GetProperty("items").GetArrayLength());
        Assert.Contains(templates.GetProperty("items").EnumerateArray(), t => t.GetProperty("sections").EnumerateArray().Any(s => s.GetProperty("kind").GetString() == "checklist"));

        // Page through every handover: none twice, none missing, the latest first; drafts are only their author's.
        var ids = new List<string>();
        var ends = new List<DateTime>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await JsonAsync(await GetAsync("/api/v1/handovers?limit=7" + (cursor is null ? "" : "&cursor=" + cursor)));
            foreach (var item in page.GetProperty("items").EnumerateArray())
            {
                ids.Add(item.GetProperty("id").GetString()!);
                ends.Add(item.GetProperty("shiftEnd").GetDateTime());
                Assert.NotEqual("draft", item.GetProperty("status").GetString());
            }
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 50);
        await using (var db = await fixture.Db.CreateDbContextAsync())
        {
            Assert.Equal(await db.Handovers.CountAsync(h => h.Status != HandoverStatus.Draft), ids.Distinct().Count());
        }
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ends.OrderDescending(), ends);
        Assert.True(pages > 1);

        var filtered = await JsonAsync(await GetAsync($"/api/v1/handovers?team={await TeamIdAsync("Warehouse")}&status=acknowledged&q=cold"));
        Assert.NotEmpty(filtered.GetProperty("items").EnumerateArray());
        Assert.All(filtered.GetProperty("items").EnumerateArray(), h => Assert.Equal(("Warehouse", "acknowledged"),
            (h.GetProperty("team").GetProperty("name").GetString(), h.GetProperty("status").GetString())));
        foreach (var bad in new[] { "?limit=0", "?limit=101", "?status=lost", "?from=22.3.2027", "?cursor=%%%" })
        {
            var response = await GetAsync("/api/v1/handovers" + bad);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, bad);
            Assert.Equal("validation", (await JsonAsync(response)).GetProperty("error").GetString());
        }

        // A handover in full: its content, without the names or addresses of people.
        var amended = filtered.GetProperty("items").EnumerateArray().Select(h => h.GetProperty("id").GetString()).First();
        var detail = await GetAsync($"/api/v1/handovers/{amended}");
        Assert.Equal("no-store", detail.Headers.CacheControl!.ToString());
        var text = await detail.Content.ReadAsStringAsync();
        var handover = JsonDocument.Parse(text).RootElement;
        Assert.NotEmpty(handover.GetProperty("sections").EnumerateArray());
        Assert.StartsWith("https://handovers.example.com/handovers/", handover.GetProperty("url").GetString(), StringComparison.Ordinal);
        await using (var db = await fixture.Db.CreateDbContextAsync())
        {
            foreach (var user in await db.Users.ToListAsync())
            {
                Assert.DoesNotContain(user.Name, text, StringComparison.Ordinal);
                Assert.DoesNotContain(user.Email, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task A_checklist_app_creates_a_handover_once_per_idempotency_key()
    {
        var warehouse = await TeamIdAsync("Warehouse");
        var end = DateTime.UtcNow.AddMinutes(-5);
        var body = NewHandover(warehouse, "Closing round " + Guid.NewGuid().ToString("N")[..6], end);
        var key = "checklists:run:" + Guid.NewGuid().ToString("N");

        var created = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var handover = await JsonAsync(created);
        var id = handover.GetProperty("id").GetString();
        Assert.Equal($"/api/v1/handovers/{id}", created.Headers.Location!.OriginalString);
        Assert.Equal(("submitted", "high", "business-checklists", "Checklists", "https://checklists.example.com/runs/7"),
            (handover.GetProperty("status").GetString(), handover.GetProperty("priority").GetString(),
             handover.GetProperty("source").GetProperty("app").GetString(), handover.GetProperty("source").GetProperty("title").GetString(),
             handover.GetProperty("source").GetProperty("url").GetString()));
        var checklist = handover.GetProperty("sections")[0];
        Assert.Equal(("checklist", 2, false), (checklist.GetProperty("kind").GetString(), checklist.GetProperty("items").GetArrayLength(),
            checklist.GetProperty("items")[1].GetProperty("checked").GetBoolean()));
        Assert.Equal(("urgent", "open", false), (handover.GetProperty("followUps")[0].GetProperty("priority").GetString(),
            handover.GetProperty("followUps")[0].GetProperty("status").GetString(), handover.GetProperty("followUps")[0].GetProperty("assigned").GetBoolean()));

        // A retry answers the same handover with 200; the same key with another body is refused.
        var again = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, key);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(id, (await JsonAsync(again)).GetProperty("id").GetString());
        var other = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, NewHandover(warehouse, "Another", end), key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Equal("idempotency_key_reused", (await JsonAsync(other)).GetProperty("error").GetString());
        // The fingerprint is the method, the path and the body, so the key on another endpoint is refused too.
        var otherEndpoint = await SendAsync(HttpMethod.Post, $"/api/v1/follow-ups/{Guid.NewGuid()}/complete", fixture.WriteKey, body, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherEndpoint.StatusCode);
        Assert.Equal("idempotency_key_reused", (await JsonAsync(otherEndpoint)).GetProperty("error").GetString());
        var invalidKey = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, "not valid");
        Assert.Equal("idempotency_key_invalid", (await JsonAsync(invalidKey)).GetProperty("error").GetString());

        // The handover is the integration's, recorded in the audit trail, and announced to the team as usual.
        await using var db = await fixture.Db.CreateDbContextAsync();
        var stored = await db.Handovers.SingleAsync(h => h.Uid == Guid.Parse(id!));
        Assert.Equal(((int?)null, "Checklists"), (stored.AuthorId, stored.SourceName));
        Assert.Equal(1, await db.Handovers.CountAsync(h => h.Title == stored.Title));
        Assert.Contains(await db.AuditEntries.Where(e => e.HandoverId == stored.Id).Select(e => e.ActorName).ToListAsync(), n => n == "API key: Checklists");

        // The next shift acknowledges it in the app like any other.
        var employee = await db.Users.SingleAsync(u => u.Email == "oliver@example.com");
        await app.Services.GetRequiredService<HandoverService>().AcknowledgeAsync(Actor.For(employee), stored.Id, null, "Read.");
    }

    [Fact]
    public async Task Requests_at_the_same_moment_with_one_key_create_one_handover()
    {
        var body = NewHandover(await TeamIdAsync("Reception"), "Parallel " + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.AddMinutes(-1));
        var key = "parallel-" + Guid.NewGuid().ToString("N");
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, key)));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Conflict }));
        await using var db = await fixture.Db.CreateDbContextAsync();
        var title = JsonSerializer.SerializeToElement(body).GetProperty("title").GetString();
        Assert.Equal(1, await db.Handovers.CountAsync(h => h.Title == title));
    }

    [Fact]
    public async Task Invalid_handovers_are_refused_with_the_reason()
    {
        var warehouse = await TeamIdAsync("Warehouse");
        async Task Refused(object body, string error)
        {
            var response = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{error}: {response.StatusCode}");
            Assert.Equal(error, (await JsonAsync(response)).GetProperty("error").GetString());
        }
        var now = DateTime.UtcNow;
        await Refused(new { title = "No team", shiftStart = now.AddHours(-1), shiftEnd = now }, "validation");
        await Refused(new { team = Guid.NewGuid(), title = "Unknown team", shiftStart = now.AddHours(-1), shiftEnd = now }, "team");
        await Refused(new { team = warehouse, title = "", shiftStart = now.AddHours(-1), shiftEnd = now }, "title");
        await Refused(new { team = warehouse, title = "Backwards", shiftStart = now, shiftEnd = now.AddHours(-1) }, "shift");
        await Refused(new { team = warehouse, title = "Future", shiftStart = now.AddDays(3), shiftEnd = now.AddDays(3).AddHours(8) }, "shift_future");
        await Refused(new { team = warehouse, title = "Priority", shiftStart = now.AddHours(-1), shiftEnd = now, priority = "asap" }, "validation");
        await Refused(new { team = warehouse, title = "Source", shiftStart = now.AddHours(-1), shiftEnd = now, source = new { url = "javascript:alert(1)" } }, "validation");
        await Refused(new { team = warehouse, title = "Area", shiftStart = now.AddHours(-1), shiftEnd = now, workArea = Guid.NewGuid() }, "work_area");
        await Refused("{ not json", "invalid_json");
    }

    [Fact]
    public async Task Follow_ups_are_listed_and_completed_by_integrations()
    {
        var page = await JsonAsync(await GetAsync("/api/v1/follow-ups?limit=2"));
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        Assert.All(page.GetProperty("items").EnumerateArray(), f => Assert.Equal("open", f.GetProperty("status").GetString()));
        var next = await JsonAsync(await GetAsync("/api/v1/follow-ups?limit=2&cursor=" + page.GetProperty("nextCursor").GetString()));
        Assert.DoesNotContain(next.GetProperty("items")[0].GetProperty("id").GetString(),
            page.GetProperty("items").EnumerateArray().Select(f => f.GetProperty("id").GetString()));
        var done = await JsonAsync(await GetAsync("/api/v1/follow-ups?status=done"));
        Assert.All(done.GetProperty("items").EnumerateArray(), f => Assert.Equal("done", f.GetProperty("status").GetString()));

        var id = page.GetProperty("items")[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/follow-ups/{id}/complete", fixture.ReadKey, new { note = "x" })).StatusCode);
        var completed = await SendAsync(HttpMethod.Post, $"/api/v1/follow-ups/{id}/complete", fixture.WriteKey, new { note = "Seal replaced." }, "complete-" + id);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var followUp = await JsonAsync(completed);
        Assert.Equal("done", followUp.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, followUp.GetProperty("completedAt").ValueKind);
        // Done twice is done once, also without a key and without a body.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, $"/api/v1/follow-ups/{id}/complete", fixture.WriteKey)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/follow-ups/{Guid.NewGuid()}/complete", fixture.WriteKey)).StatusCode);

        await using var db = await fixture.Db.CreateDbContextAsync();
        var stored = await db.FollowUps.SingleAsync(f => f.Uid == Guid.Parse(id!));
        Assert.Equal((FollowUpStatus.Done, "Seal replaced.", (int?)null), (stored.Status, stored.CompletionNote, stored.CompletedById));
    }

    [Fact]
    public async Task Versions_are_etags_and_a_stale_if_match_changes_nothing()
    {
        var body = NewHandover(await TeamIdAsync("Facilities"), "Versions " + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.AddMinutes(-2));
        var key = "versions-" + Guid.NewGuid().ToString("N");
        var created = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var handover = await JsonAsync(created);
        var tag = $"\"{handover.GetProperty("version").GetInt32()}\"";
        Assert.Equal(tag, created.Headers.ETag!.Tag);
        Assert.False(created.Headers.ETag.IsWeak);
        // A replay and a read of the handover carry the same tag.
        var replayed = await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body, key);
        Assert.Equal(("true", tag), (replayed.Headers.GetValues("Idempotent-Replayed").Single(), replayed.Headers.ETag!.Tag));
        var read = await GetAsync($"/api/v1/handovers/{handover.GetProperty("id").GetString()}");
        Assert.Equal(tag, read.Headers.ETag!.Tag);
        // Lists carry the versions in the items, not as a tag.
        Assert.Null((await GetAsync("/api/v1/follow-ups?limit=1")).Headers.ETag);

        var followUp = handover.GetProperty("followUps")[0];
        var id = followUp.GetProperty("id").GetString();
        var version = followUp.GetProperty("version").GetInt32();
        async Task<HttpResponseMessage> CompleteAsync(string ifMatch)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/follow-ups/{id}/complete", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fixture.WriteKey);
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            request.Headers.Add("Accept-Language", "fi");
            return await app.Client().SendAsync(request);
        }

        // A stale, weak or unquoted tag answers 412 version_mismatch, and the follow-up stays open.
        foreach (var stale in new[] { $"\"{version + 1}\"", $"W/\"{version}\"", version.ToString(System.Globalization.CultureInfo.InvariantCulture) })
        {
            var refused = await CompleteAsync(stale);
            Assert.True(refused.StatusCode == HttpStatusCode.PreconditionFailed, $"{stale}: {refused.StatusCode}");
            var error = await JsonAsync(refused);
            Assert.Equal("version_mismatch", error.GetProperty("error").GetString());
            Assert.StartsWith("Tietoa on muutettu", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        }
        await using (var db = await fixture.Db.CreateDbContextAsync())
        {
            var stored = await db.FollowUps.SingleAsync(f => f.Uid == Guid.Parse(id!));
            Assert.Equal((FollowUpStatus.Open, version), (stored.Status, stored.Version));
        }

        // The current tag, one of a list, completes it, and the answer has the new version as its tag.
        var completed = await CompleteAsync($"\"{version + 5}\", \"{version}\"");
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var done = await JsonAsync(completed);
        Assert.Equal(("done", version + 1), (done.GetProperty("status").GetString(), done.GetProperty("version").GetInt32()));
        Assert.Equal($"\"{version + 1}\"", completed.Headers.ETag!.Tag);
        // The tag read before the change is stale now; * matches any version.
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await CompleteAsync($"\"{version}\"")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync("*")).StatusCode);
    }

    [Fact]
    public async Task The_calendar_has_the_shifts_and_due_dates_of_a_range()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var response = await GetAsync($"/api/v1/calendar?from={today.AddDays(-7):yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}&tz=Europe/Helsinki");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        var shifts = items.Where(i => i.GetProperty("kind").GetString() == "shift").ToList();
        var due = items.Where(i => i.GetProperty("kind").GetString() == "followup_due").ToList();
        Assert.NotEmpty(shifts);
        Assert.NotEmpty(due);
        Assert.All(shifts, s => Assert.True(s.GetProperty("end").GetDateTime() > s.GetProperty("start").GetDateTime()));
        Assert.All(shifts, s => Assert.StartsWith("handover:", s.GetProperty("id").GetString(), StringComparison.Ordinal));
        Assert.All(due, d => Assert.Equal(JsonValueKind.String, d.GetProperty("date").ValueKind));

        var team = await TeamIdAsync("Facilities");
        var facilities = (await JsonAsync(await GetAsync($"/api/v1/calendar?from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}&team={team}")))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.All(facilities, i => Assert.Equal("Facilities", i.GetProperty("team").GetProperty("name").GetString()));

        foreach (var bad in new[] { "", $"?from={today:yyyy-MM-dd}", $"?from={today:yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}",
            $"?from={today:yyyy-MM-dd}&to={today.AddDays(92):yyyy-MM-dd}", $"?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}&tz=Mars/Olympus" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("/api/v1/calendar" + bad)).StatusCode);
        }
    }

    [Fact]
    public async Task A_handover_from_the_api_is_announced_to_webhooks()
    {
        User admin;
        await using (var db = await fixture.Db.CreateDbContextAsync())
        {
            admin = await db.Users.SingleAsync(u => u.Email == "admin@example.com");
        }
        var integrations = app.Services.GetRequiredService<IntegrationService>();
        var (endpoint, secret) = await integrations.CreateEndpointAsync(Actor.For(admin), "https://hooks.example.com/handovers", null, [EventTypes.HandoverSubmitted]);
        try
        {
            var body = NewHandover(await TeamIdAsync("Reception"), "Webhook " + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.AddMinutes(-1));
            var created = await JsonAsync(await SendAsync(HttpMethod.Post, "/api/v1/handovers", fixture.WriteKey, body));
            await app.Services.GetRequiredService<WebhookDispatcher>().RunOnceAsync();
            var request = fixture.Receiver.Requests.Single(r => r.Url.AbsolutePath == "/handovers");
            var cloudEvent = JsonNode.Parse(request.Body)!;
            Assert.Equal(created.GetProperty("id").GetString(), (string)cloudEvent["subject"]!);
            Assert.Equal(EventTypes.HandoverSubmitted, (string)cloudEvent["type"]!);
            var timestamp = long.Parse(request.Headers["webhook-timestamp"], System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(WebhookSigner.Verify(WebhookSigner.KeyOf(secret), request.Headers["webhook-id"], timestamp, request.Body, request.Headers["webhook-signature"]));
        }
        finally
        {
            await integrations.DeleteEndpointAsync(Actor.For(admin), endpoint.Id);
        }
    }

    [Fact]
    public async Task The_integrations_page_is_for_administrators()
    {
        var admin = await app.SignInAsync("admin@example.com");
        var page = await admin.GetAsync(new Uri("/admin/integrations", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Checklists", html, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.WriteKey, html, StringComparison.Ordinal);
        var supervisor = await app.SignInAsync("supervisor@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync(new Uri("/admin/integrations", UriKind.Relative))).StatusCode);
    }
}
