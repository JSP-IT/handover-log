using System.Text;
using System.Text.Json.Nodes;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using LateApexEarlySpeed.Json.Schema;
using static HandoverLog.Tests.TestApp;

namespace HandoverLog.Tests;

/// <summary>
/// The events the app emits, checked with a JSON Schema 2020-12 validator against the event envelope of the JSP-IT
/// interoperability standard 1.0.0 (copied in Interoperability/, see its README) and against the app's own schema of
/// each event type in docs/events.
/// </summary>
public sealed class InteroperabilityTests : IAsyncLifetime
{
    /// <summary>Where the standard's schemas live; their base URI, so that event.schema.json finds common.schema.json.</summary>
    private const string StandardSchemas = "https://github.com/JSP-IT-Solutions-Group/.github/blob/main/docs/interoperability/schemas/";

    private static readonly string Copies = Path.Combine(LocalizationTests.FindRoot(), "tests", "HandoverLog.Tests", "Interoperability");
    private static readonly string AppSchemas = Path.Combine(LocalizationTests.FindRoot(), "docs", "events");

    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    /// <summary>The standard's event schema; it has no <c>$id</c>, so it gets its address in the standard's repository.</summary>
    internal static JsonValidator StandardValidator()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Copies, "event.schema.json")))!.AsObject();
        Assert.False(schema.ContainsKey("$id"), "The copy is unchanged: the standard's schema has no $id.");
        schema["$id"] = StandardSchemas + "event.schema.json";
        var validator = new JsonValidator(schema.ToJsonString());
        validator.AddExternalDocument(File.ReadAllText(Path.Combine(Copies, "common.schema.json")), new Uri(StandardSchemas + "common.schema.json"));
        return validator;
    }

    /// <summary>The app's schema of an event type (docs/events), with its shared definitions.</summary>
    private static JsonValidator AppValidator(string type)
    {
        var validator = new JsonValidator(File.ReadAllText(Path.Combine(AppSchemas, type[EventTypes.Prefix.Length..] + ".schema.json")));
        validator.AddExternalDocument(File.ReadAllText(Path.Combine(AppSchemas, "common.schema.json")));
        return validator;
    }

    internal static void AssertValid(JsonValidator validator, string json, string what)
    {
        var result = validator.Validate(json);
        Assert.True(result.IsValid, $"{what}: " + string.Join("; ", result.ValidationErrors.Select(e => $"{e.Keyword} at '{e.InstanceLocation}': {e.ErrorMessage}")));
    }

    [Fact]
    public async Task Every_emitted_event_validates_against_the_standards_event_schema()
    {
        var team = await app.TeamAsync("Warehouse");
        var admin = await app.UserAsync("Helen", UserRole.Admin);
        var author = await app.UserAsync("Anna", UserRole.Employee, team);
        var reader = await app.UserAsync("Ben", UserRole.Employee, team);
        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(As(admin), "https://hooks.example.com/in", null, ["*"]);

        // Every event type: submitted with an assigned follow-up, acknowledged, amended, the follow-up completed, and
        // the administrator's test event.
        var handover = await app.SubmittedAsync(author, team, "Night shift", reader.Id);
        await app.Handovers.AcknowledgeAsync(As(reader), handover.Id, null, "Read.");
        await app.Handovers.AmendAsync(As(author), handover.Id, "Missing detail", "The cold room door was also checked.");
        await app.Handovers.CompleteFollowUpAsync(As(reader), (await app.LoadAsync(handover.Id)).FollowUps[0].Id, "Done.");
        await app.Integrations.SendTestAsync(As(admin), endpoint.Id);
        Assert.Equal(6, await app.Dispatcher.RunOnceAsync());

        var requests = app.Receiver.Requests.ToList();
        var types = new List<string>();
        var standard = StandardValidator();
        foreach (var request in requests)
        {
            Assert.Equal("application/cloudevents+json", request.ContentType);
            var json = Encoding.UTF8.GetString(request.Body);
            var cloudEvent = JsonNode.Parse(json)!;
            var type = (string)cloudEvent["type"]!;
            types.Add(type);
            AssertValid(standard, json, type + " against the standard's event.schema.json");
            AssertValid(AppValidator(type), json, type + " against docs/events");

            // A rule that a schema cannot express: the app id of source and type agree.
            var appId = ((string)cloudEvent["source"]!).Split(':')[2];
            Assert.Equal("handover-log", appId);
            Assert.StartsWith($"fi.jsp-it.{appId}.", type, StringComparison.Ordinal);
            // The webhook-id is the event id.
            Assert.Equal((string)cloudEvent["id"]!, request.Headers["webhook-id"]);
        }
        Assert.Equal(EventTypes.All.Append(EventTypes.Test).Order(), types.Distinct().Order());
    }

    [Fact]
    public void The_standards_schema_refuses_what_it_must()
    {
        // A valid event of the app, then one change at a time that the standard does not allow. This also shows that
        // the validator follows the $refs into common.schema.json.
        const string Valid = """
            {"specversion":"1.0","id":"6c1d0f3e-2a4b-4c5d-9e6f-7a8b9c0d1e2f","source":"urn:jsp-it:handover-log:test-installation",
             "type":"fi.jsp-it.handover-log.handover.submitted.v1","time":"2027-03-22T03:55:00.000Z",
             "subject":"8d1e2f3a-4b5c-4d6e-8f70-1a2b3c4d5e66","datacontenttype":"application/json","data":{}}
            """;
        var validator = StandardValidator();
        AssertValid(validator, Valid, "the valid event");

        var changes = new Dictionary<string, Action<JsonObject>>
        {
            ["id that is not a UUID"] = e => e["id"] = "event-1",
            ["app id with an underscore"] = e => e["type"] = "fi.jsp-it.handover_log.handover.submitted.v1",
            ["type without a version"] = e => e["type"] = "fi.jsp-it.handover-log.handover.submitted",
            ["source that is not a JSP-IT URN"] = e => e["source"] = "https://handovers.example.com",
            ["time with an offset"] = e => e["time"] = "2027-03-22T05:55:00+02:00",
            ["missing subject"] = e => e.Remove("subject"),
            ["other content type"] = e => e["datacontenttype"] = "text/plain",
            ["data that is not an object"] = e => e["data"] = "text",
            ["extension attribute with capitals"] = e => e["traceParent"] = "x",
        };
        foreach (var (name, change) in changes)
        {
            var invalid = JsonNode.Parse(Valid)!.AsObject();
            change(invalid);
            Assert.False(validator.Validate(invalid.ToJsonString()).IsValid, name);
        }
    }
}

/// <summary>The examples of docs/openapi.json, validated against their schemas (JSON Schema 2020-12, the dialect of OpenAPI 3.1).</summary>
public sealed class OpenApiExampleTests
{
    private static readonly JsonObject Document =
        JsonNode.Parse(File.ReadAllText(Path.Combine(LocalizationTests.FindRoot(), "docs", "openapi.json")))!.AsObject();

    /// <summary>
    /// A validator for a schema of the document. The schema becomes the root of a JSON Schema document with the
    /// document's component schemas as <c>$defs</c>, so that its <c>$ref</c>s resolve. (The whole OpenAPI document
    /// cannot be the root: the validator would read OpenAPI fields such as a parameter's <c>required</c> as keywords.)
    /// </summary>
    private static JsonValidator Validator(JsonNode schema)
    {
        var root = schema.DeepClone().AsObject();
        root["$defs"] = Document["components"]!["schemas"]!.DeepClone();
        return new JsonValidator(root.ToJsonString().Replace("#/components/schemas/", "#/$defs/", StringComparison.Ordinal));
    }

    private static JsonValidator Component(string name) => Validator(Document["components"]!["schemas"]![name]!);

    /// <summary>Every media type with a schema and examples: where it is, the example's name, the schema and the example.</summary>
    private static List<(string Where, string Name, JsonNode Schema, string Value)> Examples()
    {
        var found = new List<(string, string, JsonNode, string)>();
        void Walk(JsonNode? node, string pointer)
        {
            if (node is JsonObject obj)
            {
                if (obj["schema"] is { } schema && obj["examples"] is JsonObject examples)
                {
                    found.AddRange(examples.Select(e => (pointer, e.Key, schema, e.Value!["value"]!.ToJsonString())));
                }
                foreach (var (key, child) in obj)
                {
                    Walk(child, pointer + "/" + key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal));
                }
            }
            else if (node is JsonArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    Walk(array[i], pointer + "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
        }
        Walk(Document, "");
        return found;
    }

    [Fact]
    public void Every_example_validates_against_its_schema()
    {
        var examples = Examples();
        Assert.True(examples.Count >= 14, $"Only {examples.Count} examples were found.");
        foreach (var (where, name, schema, value) in examples)
        {
            InteroperabilityTests.AssertValid(Validator(schema), value, $"{where} example {name}");
        }

        // The webhook's example is also an event of the standard.
        var webhook = Assert.Single(examples, e => e.Where.StartsWith("/webhooks/", StringComparison.Ordinal));
        InteroperabilityTests.AssertValid(InteroperabilityTests.StandardValidator(), webhook.Value, "the webhook example against the standard's event.schema.json");
    }

    [Fact]
    public void The_schemas_refuse_examples_that_do_not_fit()
    {
        // Proof that the validation reaches the schemas through the document's $refs.
        var error = Component("Error");
        Assert.True(error.Validate("""{"error": "validation", "message": "x"}""").IsValid);
        Assert.False(error.Validate("""{"error": "Not a code", "message": "x"}""").IsValid);
        Assert.False(error.Validate("""{"error": "validation"}""").IsValid);
        var followUp = Component("FollowUp");
        Assert.False(followUp.Validate("""{"id": "x", "handoverId": "y", "title": "t", "priority": "asap", "status": "open", "dueDate": null, "assigned": false, "completedAt": null, "version": 1}""").IsValid);
    }
}
