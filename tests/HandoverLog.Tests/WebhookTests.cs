using System.Text;
using System.Text.Json;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Integration;
using Microsoft.EntityFrameworkCore;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

public sealed class WebhookSignatureTests
{
    // The test vectors of the JSP-IT interoperability standard. The first is the public example of the Standard Webhooks
    // specification. Keys are written without the "whsec_" prefix, as in the vectors, so that secret scanners do not
    // take them for real secrets.
    private const string CloudEventBody = """{"specversion":"1.0","id":"0f8e5c2a-3b4d-4e6f-8a1b-2c3d4e5f6a7b","source":"urn:jsp-it:example-app:5b1f0c0e-8d7a-4f61-9a43-2f0d6c1e9b77","type":"fi.jsp-it.example-app.record.created.v1","time":"2026-12-09T08:30:00Z","subject":"rec-1024","datacontenttype":"application/json","data":{"id":"rec-1024","name":"Fire safety inspection","status":"open","dueDate":"2027-01-15","owner":"u-17","updatedAt":"2026-12-09T08:30:00Z","url":"https://example-app.example.com/records/rec-1024"}}""";
    private const string CurrentKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    private const string PreviousKey = "ICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj8=";
    private const string EventId = "0f8e5c2a-3b4d-4e6f-8a1b-2c3d4e5f6a7b";

    [Theory]
    [InlineData("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", "msg_p5jXN8AQM9LWM0D4loKWxJek", 1614265330L, """{"test": 2432232314}""", "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=")]
    [InlineData(CurrentKey, EventId, 1796805005L, CloudEventBody, "v1,PkOA3ZoLZIX4SHmIGcIOJMYKAfR5pntBDqOXA3a0ICA=")]
    [InlineData(PreviousKey, EventId, 1796805005L, CloudEventBody, "v1,t+C2vu/IZVNaG6+x7sjMfazt00D2ngRltquglvvysJk=")]
    public void Signatures_match_the_test_vectors(string key, string id, long timestamp, string body, string signature)
    {
        Assert.Equal(signature, WebhookSigner.Sign(WebhookSigner.KeyOf(key), id, timestamp, Encoding.UTF8.GetBytes(body)));
        // The same key as an administrator sees it, with the prefix.
        Assert.Equal(signature, WebhookSigner.Sign(WebhookSigner.KeyOf(WebhookSigner.SecretPrefix + key), id, timestamp, Encoding.UTF8.GetBytes(body)));
    }

    [Theory]
    [InlineData(EventId, CloudEventBody, "v1,t+C2vu/IZVNaG6+x7sjMfazt00D2ngRltquglvvysJk= v1,PkOA3ZoLZIX4SHmIGcIOJMYKAfR5pntBDqOXA3a0ICA=", true)]
    [InlineData(EventId, CloudEventBody, "v1,t+C2vu/IZVNaG6+x7sjMfazt00D2ngRltquglvvysJk=", false)]
    [InlineData(EventId, CloudEventBody, "v2a,PkOA3ZoLZIX4SHmIGcIOJMYKAfR5pntBDqOXA3a0ICA=", false)]
    [InlineData("7c2d9e41-5a6b-4c8d-9e0f-1a2b3c4d5e6f", CloudEventBody, "v1,PkOA3ZoLZIX4SHmIGcIOJMYKAfR5pntBDqOXA3a0ICA=", false)]
    [InlineData(EventId, CloudEventBody + " ", "v1,PkOA3ZoLZIX4SHmIGcIOJMYKAfR5pntBDqOXA3a0ICA=", false)]
    public void Verification_follows_the_test_vectors(string id, string body, string header, bool valid) =>
        Assert.Equal(valid, WebhookSigner.Verify(WebhookSigner.KeyOf(CurrentKey), id, 1796805005, Encoding.UTF8.GetBytes(body), header));

    [Fact]
    public void New_secrets_have_32_random_bytes()
    {
        var a = WebhookSigner.NewSecret();
        var b = WebhookSigner.NewSecret();
        Assert.StartsWith(WebhookSigner.SecretPrefix, a, StringComparison.Ordinal);
        Assert.Equal(32, WebhookSigner.KeyOf(a).Length);
        Assert.NotEqual(a, b);
        Assert.Throws<FormatException>(() => WebhookSigner.KeyOf("c2hvcnQ="));
    }

    [Fact]
    public void The_backoff_is_about_a_day_with_jitter()
    {
        var expected = new[] { 5.0, 60, 300, 1800, 7200, 21600, 54000 };
        for (var i = 0; i < expected.Length; i++)
        {
            var delay = WebhookDispatcher.Delay(i + 1)!.Value.TotalSeconds;
            Assert.InRange(delay, expected[i] * 0.8, expected[i] * 1.2);
        }
        Assert.Null(WebhookDispatcher.Delay(8));
        Assert.InRange(expected.Sum() / 3600, 23, 25);
    }

    [Theory]
    [InlineData("https://hooks.example.com/in", false, true)]
    [InlineData("https://hooks.example.com:8443/in?team=1", false, true)]
    [InlineData("http://hooks.example.com/in", false, false)]
    [InlineData("https://user:pass@hooks.example.com/in", false, false)]
    [InlineData("https://localhost/in", false, false)]
    [InlineData("https://127.0.0.1/in", true, false)]
    [InlineData("https://[::1]/in", true, false)]
    [InlineData("https://169.254.169.254/latest/meta-data", true, false)]
    [InlineData("https://10.1.2.3/in", false, false)]
    [InlineData("https://10.1.2.3/in", true, true)]
    [InlineData("https://192.168.1.10/in", false, false)]
    [InlineData("https://[fd00:ec2::254]/in", false, false)]
    [InlineData("ftp://hooks.example.com/in", false, false)]
    [InlineData("hooks.example.com", false, false)]
    public void Only_https_addresses_of_allowed_networks_are_accepted(string url, bool allowPrivate, bool allowed) =>
        Assert.Equal(allowed, new OutboundGuard(allowPrivate).IsAllowedUrl(url));
}

/// <summary>The outbox, the dispatcher and the administration of keys and endpoints, on the application's services.</summary>
public sealed class WebhookDeliveryTests : IAsyncLifetime
{
    private TestApp app = null!;
    private Team team = null!;
    private User admin = null!;
    private User author = null!;
    private User reader = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        team = await app.TeamAsync("Warehouse");
        admin = await app.UserAsync("Helen", UserRole.Admin);
        author = await app.UserAsync("Anna", UserRole.Employee, team);
        reader = await app.UserAsync("Ben", UserRole.Employee, team);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<List<WebhookDelivery>> DeliveriesAsync()
    {
        await using var db = await app.Db.CreateDbContextAsync();
        return await db.WebhookDeliveries.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
    }

    [Fact]
    public async Task Nothing_is_queued_or_sent_without_an_enabled_endpoint()
    {
        await app.SubmittedAsync(author, team, assigneeId: reader.Id);
        Assert.Empty(await DeliveriesAsync());

        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, ["*"]);
        await app.Integrations.UpdateEndpointAsync(As(admin), endpoint.Id, endpoint.Url, null, ["*"], enabled: false);
        await app.SubmittedAsync(author, team, "Second");
        Assert.Empty(await DeliveriesAsync());
        Assert.Equal(0, await app.Dispatcher.RunOnceAsync());
        Assert.Empty(app.Receiver.Requests);
    }

    [Fact]
    public async Task Events_are_signed_cloud_events_that_name_no_people()
    {
        var (endpoint, secret) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", "Checklists", ["*"]);
        var handover = await app.SubmittedAsync(author, team, "Night shift", reader.Id);
        var loaded = await app.LoadAsync(handover.Id);
        var deliveries = await DeliveriesAsync();
        Assert.Equal([EventTypes.HandoverSubmitted, EventTypes.FollowUpAssigned], deliveries.Select(d => d.EventType));
        Assert.All(deliveries, d => Assert.Equal((DeliveryStatus.Pending, endpoint.Id), (d.Status, d.EndpointId)));

        Assert.Equal(2, await app.Dispatcher.RunOnceAsync());
        var requests = app.Receiver.Requests.ToList();
        Assert.Equal(2, requests.Count);
        var first = requests[0];
        Assert.Equal("https://hooks.example.com/in", first.Url.ToString());
        Assert.Equal("application/cloudevents+json", first.ContentType);
        Assert.Equal(deliveries[0].EventId.ToString(), first.Headers["webhook-id"]);
        var timestamp = long.Parse(first.Headers["webhook-timestamp"], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(app.Time.GetUtcNow().ToUnixTimeSeconds(), timestamp);
        Assert.True(WebhookSigner.Verify(WebhookSigner.KeyOf(secret), first.Headers["webhook-id"], timestamp, first.Body, first.Headers["webhook-signature"]));
        Assert.False(WebhookSigner.Verify(WebhookSigner.KeyOf(WebhookSigner.NewSecret()), first.Headers["webhook-id"], timestamp, first.Body,
            first.Headers["webhook-signature"]));

        var json = JsonDocument.Parse(first.Body).RootElement;
        Assert.Equal("1.0", json.GetProperty("specversion").GetString());
        Assert.Equal(deliveries[0].EventId.ToString(), json.GetProperty("id").GetString());
        Assert.Equal("urn:jsp-it:handover-log:test-installation", json.GetProperty("source").GetString());
        Assert.Equal("fi.jsp-it.handover-log.handover.submitted.v1", json.GetProperty("type").GetString());
        Assert.Equal("2027-03-22T06:00:00.000Z", json.GetProperty("time").GetString());
        Assert.Equal(loaded.Uid.ToString(), json.GetProperty("subject").GetString());
        Assert.Equal("application/json", json.GetProperty("datacontenttype").GetString());
        var data = json.GetProperty("data");
        Assert.Equal(("Night shift", "submitted", "normal", "Warehouse"), (data.GetProperty("handover").GetProperty("title").GetString(),
            data.GetProperty("handover").GetProperty("status").GetString(), data.GetProperty("handover").GetProperty("priority").GetString(),
            data.GetProperty("handover").GetProperty("team").GetProperty("name").GetString()));
        var body = Encoding.UTF8.GetString(first.Body);
        foreach (var personal in new[] { "Anna", "Ben", "@example.com" })
        {
            Assert.DoesNotContain(personal, body, StringComparison.Ordinal);
        }

        var followUp = JsonDocument.Parse(requests[1].Body).RootElement;
        Assert.Equal(loaded.FollowUps[0].Uid.ToString(), followUp.GetProperty("subject").GetString());
        Assert.True(followUp.GetProperty("data").GetProperty("followUp").GetProperty("assigned").GetBoolean());

        Assert.All(await DeliveriesAsync(), d => Assert.Equal((DeliveryStatus.Delivered, 1, 200), (d.Status, d.Attempts, d.LastStatusCode)));
        Assert.Equal(0, await app.Dispatcher.RunOnceAsync());
    }

    [Fact]
    public async Task Failed_deliveries_are_retried_with_the_same_id_and_client_errors_are_not()
    {
        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, [EventTypes.HandoverSubmitted]);
        await app.SubmittedAsync(author, team);
        app.Receiver.Answers.Enqueue(503);
        await app.Dispatcher.RunOnceAsync();
        var delivery = Assert.Single(await DeliveriesAsync());
        Assert.Equal((DeliveryStatus.Pending, 1, 503), (delivery.Status, delivery.Attempts, delivery.LastStatusCode));
        Assert.InRange((delivery.NextAttemptUtc!.Value - app.Time.GetUtcNow().UtcDateTime).TotalSeconds, 4, 6);

        // Not before its time.
        Assert.Equal(0, await app.Dispatcher.RunOnceAsync());
        app.Time.Advance(TimeSpan.FromSeconds(7));
        app.Receiver.Answers.Enqueue(0);
        await app.Dispatcher.RunOnceAsync();
        delivery = Assert.Single(await DeliveriesAsync());
        Assert.Equal((DeliveryStatus.Pending, 2, (int?)null), (delivery.Status, delivery.Attempts, delivery.LastStatusCode));
        Assert.Contains("Connection refused", delivery.LastError, StringComparison.Ordinal);

        app.Time.Advance(TimeSpan.FromMinutes(2));
        await app.Dispatcher.RunOnceAsync();
        delivery = Assert.Single(await DeliveriesAsync());
        Assert.Equal((DeliveryStatus.Delivered, 3), (delivery.Status, delivery.Attempts));
        Assert.Single(app.Receiver.Requests.Select(r => r.Headers["webhook-id"]).Distinct());
        Assert.Equal(3, app.Receiver.Requests.Count);

        // A client error is final.
        await app.SubmittedAsync(author, team, "Second");
        app.Receiver.Answers.Enqueue(400);
        await app.Dispatcher.RunOnceAsync();
        app.Time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await app.Dispatcher.RunOnceAsync());
        var refused = (await DeliveriesAsync()).Last();
        Assert.Equal((DeliveryStatus.Failed, 1, (int?)400), (refused.Status, refused.Attempts, refused.LastStatusCode));
        Assert.True((await app.Integrations.EndpointsAsync()).Single().Endpoint.IsEnabled);
        Assert.Equal(endpoint.Id, (await app.Integrations.EndpointsAsync()).Single().Endpoint.Id);
    }

    [Fact]
    public async Task A_delivery_gives_up_after_about_a_day_and_gone_turns_the_endpoint_off()
    {
        await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, [EventTypes.HandoverSubmitted]);
        await app.SubmittedAsync(author, team);
        for (var i = 0; i < 8; i++)
        {
            app.Receiver.Answers.Enqueue(500);
            Assert.Equal(1, await app.Dispatcher.RunOnceAsync());
            app.Time.Advance(TimeSpan.FromHours(20));
        }
        var delivery = Assert.Single(await DeliveriesAsync());
        Assert.Equal((DeliveryStatus.Failed, 8, (DateTime?)null), (delivery.Status, delivery.Attempts, delivery.NextAttemptUtc));
        Assert.Equal(1, (await app.Integrations.EndpointsAsync()).Single().Failed);

        // 410 Gone: the endpoint is turned off and what waits for it is cancelled.
        await app.SubmittedAsync(author, team, "Second");
        await app.SubmittedAsync(author, team, "Third");
        app.Receiver.Answers.Enqueue(410);
        await app.Dispatcher.RunOnceAsync();
        Assert.False((await app.Integrations.EndpointsAsync()).Single().Endpoint.IsEnabled);
        Assert.Equal([DeliveryStatus.Failed, DeliveryStatus.Failed, DeliveryStatus.Cancelled], (await DeliveriesAsync()).Select(d => d.Status));
    }

    [Fact]
    public async Task Endpoints_get_only_the_events_they_subscribe_to()
    {
        await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/ack", null, [EventTypes.HandoverAcknowledged, EventTypes.FollowUpCompleted]);
        var handover = await app.SubmittedAsync(author, team, assigneeId: reader.Id);
        Assert.Empty(await DeliveriesAsync());
        await app.Handovers.AcknowledgeAsync(As(reader), handover.Id, null, null);
        var followUp = (await app.LoadAsync(handover.Id)).FollowUps[0];
        await app.Handovers.CompleteFollowUpAsync(As(reader), followUp.Id, "Done.");
        await app.Handovers.AmendAsync(As(author), handover.Id, "Correction", "Two pallets.");
        Assert.Equal([EventTypes.HandoverAcknowledged, EventTypes.FollowUpCompleted], (await DeliveriesAsync()).Select(d => d.EventType));
        Assert.Throws<HandoverException>(() => app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/x", null, ["unknown"]).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task Keys_and_secrets_are_shown_once_and_never_stored_exported_or_audited_in_plain_text()
    {
        var (key, apiKey) = await app.Integrations.CreateKeyAsync(As(admin), "Checklists", ApiScopes.Read | ApiScopes.Write);
        var (endpoint, secret) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, ["*"]);
        var rotated = await app.Integrations.RotateSecretAsync(As(admin), endpoint.Id);
        Assert.NotEqual(secret, rotated);
        Assert.StartsWith(IntegrationService.KeyPrefix, apiKey, StringComparison.Ordinal);
        Assert.Equal(apiKey[..12], key.Prefix);

        await using var db = await app.Db.CreateDbContextAsync();
        var stored = await db.ApiKeys.SingleAsync();
        Assert.Equal(IntegrationService.Hash(apiKey), stored.Hash);
        var storedEndpoint = await db.WebhookEndpoints.SingleAsync();
        Assert.DoesNotContain(rotated[WebhookSigner.SecretPrefix.Length..], storedEndpoint.ProtectedSecret, StringComparison.Ordinal);

        var audit = string.Join("\n", await db.AuditEntries.Select(e => e.Action + " " + e.Target + " " + e.Detail).ToListAsync());
        Assert.Contains(AuditActions.ApiKeyCreated, audit, StringComparison.Ordinal);
        Assert.Contains(AuditActions.WebhookSaved, audit, StringComparison.Ordinal);
        var export = JsonSerializer.Serialize(await SuiteExportData.ExportAsync(db, app.Time.Now), SuiteExportData.Json);
        foreach (var text in new[] { audit, export })
        {
            Assert.DoesNotContain(apiKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret[WebhookSigner.SecretPrefix.Length..], text, StringComparison.Ordinal);
            Assert.DoesNotContain(rotated[WebhookSigner.SecretPrefix.Length..], text, StringComparison.Ordinal);
            Assert.DoesNotContain(storedEndpoint.ProtectedSecret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(stored.Hash, text, StringComparison.Ordinal);
        }
        // The audit trail keeps the host of an endpoint, not its path, which may carry a token of the receiver.
        Assert.Contains("https://hooks.example.com/…", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("hooks.example.com/in", export, StringComparison.Ordinal);
        Assert.DoesNotContain("hooks.example.com/in", audit, StringComparison.Ordinal);

        // Only administrators manage integrations.
        foreach (var refused in new Func<Task>[]
        {
            () => app.Integrations.CreateKeyAsync(As(author), "Mine", ApiScopes.Read),
            () => app.Integrations.RevokeKeyAsync(As(author), key.Id),
            () => app.Integrations.CreateEndpointAsync(As(author), "https://hooks.example.com/x", null, ["*"]),
            () => app.Integrations.DeleteEndpointAsync(As(author), endpoint.Id),
            () => app.Integrations.CreateKeyAsync(Actor.Integration("API key: Checklists"), "Mine", ApiScopes.Read),
        })
        {
            Assert.Equal("forbidden", (await Assert.ThrowsAsync<HandoverException>(refused)).Key);
        }
        Assert.Equal("webhook_url", (await Assert.ThrowsAsync<HandoverException>(() =>
            app.Integrations.CreateEndpointAsync(As(admin), "https://169.254.169.254/latest", null, ["*"]))).Key);
    }

    [Fact]
    public async Task A_test_event_goes_to_the_endpoint_and_the_log_shows_it()
    {
        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, [EventTypes.FollowUpCompleted]);
        await app.Integrations.SendTestAsync(As(admin), endpoint.Id);
        await app.Dispatcher.RunOnceAsync();
        var request = Assert.Single(app.Receiver.Requests);
        Assert.Equal(EventTypes.Test, JsonDocument.Parse(request.Body).RootElement.GetProperty("type").GetString());
        var log = Assert.Single(await app.Integrations.DeliveriesAsync(endpoint.Id));
        Assert.Equal((DeliveryStatus.Delivered, EventTypes.Test), (log.Status, log.EventType));

        await app.Integrations.UpdateEndpointAsync(As(admin), endpoint.Id, endpoint.Url, null, [EventTypes.FollowUpCompleted], enabled: false);
        Assert.Equal("webhook_off", (await Assert.ThrowsAsync<HandoverException>(() => app.Integrations.SendTestAsync(As(admin), endpoint.Id))).Key);
        await app.Integrations.DeleteEndpointAsync(As(admin), endpoint.Id);
        Assert.Empty(await DeliveriesAsync());
    }

    [Fact]
    public async Task Old_deliveries_and_idempotency_keys_are_removed_by_retention()
    {
        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, ["*"]);
        await app.SubmittedAsync(author, team);
        await app.Dispatcher.RunOnceAsync();
        var store = new IdempotencyStore(app.Db, app.Time);
        var started = await store.BeginAsync("key:1", "abc", "hash");
        await store.CompleteAsync(started.RecordId, 201, "{}");

        app.Time.Advance(TimeSpan.FromDays(31));
        await app.Services.GetRequiredServiceForTest<RetentionService>().PurgeAsync();
        Assert.Empty(await app.Integrations.DeliveriesAsync(endpoint.Id));
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(0, await db.IdempotencyRecords.CountAsync());
    }
}

/// <summary>Idempotency keys on the store itself.</summary>
public sealed class IdempotencyStoreTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task A_key_is_used_once_per_caller_and_request()
    {
        var store = new IdempotencyStore(app.Db, app.Time);
        var first = await store.BeginAsync("key:1", "order-7", "hash-a");
        Assert.Equal(IdempotencyState.Started, first.State);
        Assert.Equal(IdempotencyState.InUse, (await store.BeginAsync("key:1", "order-7", "hash-a")).State);
        Assert.Equal(IdempotencyState.Reused, (await store.BeginAsync("key:1", "order-7", "hash-b")).State);
        Assert.Equal(IdempotencyState.Started, (await store.BeginAsync("key:2", "order-7", "hash-a")).State);

        await store.CompleteAsync(first.RecordId, 201, """{"id":1}""");
        var replay = await store.BeginAsync("key:1", "order-7", "hash-a");
        Assert.Equal((IdempotencyState.Replay, 201, """{"id":1}"""), (replay.State, replay.StatusCode, replay.Response));

        // After 24 hours the key is free again; a failed request frees it at once.
        app.Time.Advance(TimeSpan.FromHours(25));
        var again = await store.BeginAsync("key:1", "order-7", "hash-b");
        Assert.Equal(IdempotencyState.Started, again.State);
        await store.AbandonAsync(again.RecordId);
        Assert.Equal(IdempotencyState.Started, (await store.BeginAsync("key:1", "order-7", "hash-c")).State);
    }

    [Fact]
    public async Task Requests_at_the_same_moment_start_the_work_once()
    {
        var store = new IdempotencyStore(app.Db, app.Time);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.BeginAsync("key:1", "same", "hash")));
        Assert.Single(results, r => r.State == IdempotencyState.Started);
        Assert.All(results.Where(r => r.State != IdempotencyState.Started), r => Assert.Equal(IdempotencyState.InUse, r.State));
    }

    [Theory]
    [InlineData("order-7", true)]
    [InlineData("meeting-minutes:action:42:handover-log", true)]
    [InlineData("a_b.c", true)]
    [InlineData("", false)]
    [InlineData("with space", false)]
    [InlineData("ä", false)]
    public void Keys_follow_the_pattern(string key, bool valid) => Assert.Equal(valid, IdempotencyStore.KeyPattern().IsMatch(key));

    [Fact]
    public void Keys_of_81_characters_are_refused() => Assert.DoesNotMatch(IdempotencyStore.KeyPattern(), new string('a', 81));
}

/// <summary>The event schemas in docs/events describe what the app sends.</summary>
public sealed class EventSchemaTests
{
    private static readonly string Folder = Path.Combine(LocalizationTests.FindRoot(), "docs", "events");

    private static JsonElement Load(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, file))).RootElement;

    private static List<string> Required(JsonElement schema) => schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order().ToList();

    private static List<string> Names(object value) =>
        JsonSerializer.SerializeToElement(value, Representations.Json).EnumerateObject().Select(p => p.Name).Order().ToList();

    [Fact]
    public void Every_event_type_has_a_schema_and_nothing_else_does()
    {
        var types = EventTypes.All.Append(EventTypes.Test).ToList();
        var files = Directory.GetFiles(Folder, "*.schema.json").Select(Path.GetFileName).Where(f => f != "common.schema.json").Order().ToList();
        Assert.Equal(types.Select(t => t[EventTypes.Prefix.Length..] + ".schema.json").Order(), files);
        foreach (var type in types)
        {
            var schema = Load(type[EventTypes.Prefix.Length..] + ".schema.json");
            Assert.Equal(type, schema.GetProperty("title").GetString());
            Assert.Equal(type, schema.GetProperty("properties").GetProperty("type").GetProperty("const").GetString());
            foreach (var example in schema.GetProperty("examples").EnumerateArray())
            {
                Assert.Equal(type, example.GetProperty("type").GetString());
                Assert.StartsWith("urn:jsp-it:handover-log:", example.GetProperty("source").GetString(), StringComparison.Ordinal);
                Assert.Equal(Required(Load("common.schema.json").GetProperty("$defs").GetProperty("envelope")),
                    example.EnumerateObject().Select(p => p.Name).Order().ToList());
            }
        }
    }

    [Fact]
    public void The_shapes_of_the_data_match_the_representations()
    {
        var defs = Load("common.schema.json").GetProperty("$defs");
        var now = new DateTime(2027, 3, 22, 4, 0, 0, DateTimeKind.Utc);
        var handover = new HandoverRef(Guid.NewGuid(), new NamedRef(Guid.NewGuid(), "Warehouse"), null, "Night", null, now.AddHours(-8), now, "normal",
            "submitted", now, null, 1, null);
        Assert.Equal(Required(defs.GetProperty("handover")), Names(handover));
        Assert.Equal(Required(defs.GetProperty("followUp")),
            Names(new FollowUpRef(Guid.NewGuid(), handover.Id, "Call", "high", "open", new DateOnly(2027, 3, 22), true, null, 1)));
        Assert.Equal(Required(defs.GetProperty("amendment")), Names(new AmendmentRef(Guid.NewGuid(), now, false, null)));
        Assert.Equal(Required(Load("handover.submitted.v1.schema.json").GetProperty("properties").GetProperty("data")),
            Names(new EventData(handover, null, null)));
        Assert.Equal(Required(defs.GetProperty("envelope")), Names(CloudEvent.Create(Guid.NewGuid(), "test", EventTypes.HandoverSubmitted, now, "x", new { })));
    }
}

internal static class ServiceProviderExtensions
{
    public static T GetRequiredServiceForTest<T>(this IServiceProvider services) where T : notnull =>
        (T)(services.GetService(typeof(T)) ?? throw new InvalidOperationException(typeof(T).Name));
}
