using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HandoverLog.Domain;
using HandoverLog.Localization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HandoverLog.Suite;

/// <summary>What came of a call to Equipment Checkout.</summary>
public enum EquipmentState
{
    /// <summary>The search answered; the items are in the result (maybe none).</summary>
    Ok,

    /// <summary>Equipment Checkout has the report (also when it had it already), and the problem is linked to it.</summary>
    Linked,

    /// <summary>The person must sign in again: the session has no usable tokens, or Equipment Checkout refused the token.</summary>
    SignIn,

    /// <summary>The person has no role in Equipment Checkout, or no role that may report problems.</summary>
    NoAccess,

    /// <summary>
    /// The integration is off, the Equipment Checkout version has no equipment endpoints (before 0.3.0), or it does not
    /// know the item (removed or retired).
    /// </summary>
    Unsupported,

    /// <summary>Equipment Checkout did not answer in time, or answered something else than expected. Nothing is lost.</summary>
    Unavailable,

    /// <summary>Equipment Checkout refused the report (400), or the same key came with other details (422).</summary>
    Refused,
}

/// <summary>An item of Equipment Checkout, checked and parsed.</summary>
/// <param name="Id"></param>
/// <param name="AssetTag"></param>
/// <param name="Name"></param>
/// <param name="Category"></param>
/// <param name="Location"></param>
/// <param name="Status"></param>
/// <param name="Availability"></param>
/// <param name="Url">An http or https address that opens the item, or null.</param>
public sealed record EquipmentItem(string Id, string AssetTag, string Name, string? Category, string Location, string Status,
    string Availability, string? Url);

public sealed record EquipmentSearchResult(EquipmentState State, IReadOnlyList<EquipmentItem> Items)
{
    public static EquipmentSearchResult Of(EquipmentState state) => new(state, []);
}

/// <summary>A report as Equipment Checkout stored it: its id and address, and the item's state after it.</summary>
public sealed record EquipmentReport(string ProblemRef, string ProblemUrl, string ItemId, string ItemTag, string ItemName, string ItemStatus,
    string? ItemUrl);

/// <summary>The outcome, with Equipment Checkout's own explanation of a refusal (plain text, at most 500 characters).</summary>
public sealed record EquipmentReportResult(EquipmentState State, EquipmentReport? Report = null, string? Detail = null)
{
    public static EquipmentReportResult Of(EquipmentState state) => new(state);
}

/// <summary>What is reported: the item, the problem and the handover it was noted in.</summary>
public sealed record EquipmentReportRequest(Guid Uid, string ItemId, EquipmentProblemKind Kind, string? Note, bool TakeOutOfUse,
    string SourceTitle, string? SourceUrl);

/// <summary>
/// Finds items in Equipment Checkout (<c>GET /api/suite/equipment</c>) and reports broken and missing items there
/// (<c>POST /api/suite/equipment/{id}/problems</c>) as the signed-in person, from the server, with the person's own
/// access token. Equipment Checkout applies the person's own role. A report is idempotent (one key per problem), so
/// trying again after a failure never reports a problem twice. The answers are untrusted input: their shape is checked.
/// </summary>
public sealed partial class EquipmentCheckout(SuiteSettings suite, SuiteTokenStore tokens, IHttpClientFactory httpClients,
    ILogger<EquipmentCheckout> logger)
{
    /// <summary>The named HTTP client for calls to the other apps of the suite.</summary>
    public const string HttpClientName = "suite-apps";

    /// <summary>Equipment Checkout's app id, which is also its client id at the provider.</summary>
    public const string App = "equipment-checkout";

    public const string Path = "/api/suite/equipment";
    public const int MaxQueryLength = 100;
    public const int SearchLimit = 20;

    /// <summary>The most items read from one answer: the endpoint's own maximum.</summary>
    public const int MaxItems = 50;

    private const int MaxResponseBytes = 1024 * 1024;

    /// <summary>The integration is available: SUITE_EQUIPMENT_URL is set and single sign-on is on.</summary>
    public bool Enabled => suite.EquipmentEnabled;

    /// <summary>The Idempotency-Key of a problem's report: the same for every try, so one problem makes one report.</summary>
    public static string IdempotencyKey(Guid uid) => $"{SuiteSettings.DefaultClientId}:equipment-problem:{uid:D}";

    public async Task<EquipmentSearchResult> SearchAsync(ClaimsPrincipal user, string? query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Enabled)
        {
            return EquipmentSearchResult.Of(EquipmentState.Unsupported);
        }

        var token = await tokens.AccessTokenAsync(user, ct);
        if (token is null)
        {
            return EquipmentSearchResult.Of(EquipmentState.SignIn);
        }

        var q = (query ?? string.Empty).Trim();
        if (q.Length > MaxQueryLength)
        {
            q = q[..MaxQueryLength];
        }

        using var request = Request(HttpMethod.Get,
            $"{Path}?q={Uri.EscapeDataString(q)}&limit={SearchLimit.ToString(CultureInfo.InvariantCulture)}", token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SuiteTokenStore.CallTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return EquipmentSearchResult.Of(Failure(response.StatusCode, token));
            }

            using var document = await ReadAsync(response, timeout.Token);
            if (document is null || ParseItems(document.RootElement) is not { } items)
            {
                LogMalformed(logger);
                return EquipmentSearchResult.Of(EquipmentState.Unavailable);
            }

            return new EquipmentSearchResult(EquipmentState.Ok, items);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnavailable(logger, e.GetType().Name);
            return EquipmentSearchResult.Of(EquipmentState.Unavailable);
        }
    }

    public async Task<EquipmentReportResult> ReportAsync(ClaimsPrincipal user, EquipmentReportRequest report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(report);
        if (!Enabled || !ValidRef(report.ItemId))
        {
            return EquipmentReportResult.Of(EquipmentState.Unsupported);
        }

        var token = await tokens.AccessTokenAsync(user, ct);
        if (token is null)
        {
            return EquipmentReportResult.Of(EquipmentState.SignIn);
        }

        using var request = Request(HttpMethod.Post, $"{Path}/{Uri.EscapeDataString(report.ItemId)}/problems", token);
        request.Content = new StringContent(Body(report).ToJsonString(), Encoding.UTF8, "application/json");
        request.Headers.Add("Idempotency-Key", IdempotencyKey(report.Uid));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SuiteTokenStore.CallTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            {
                LogRefused(logger, (int)response.StatusCode);
                return new EquipmentReportResult(EquipmentState.Refused, Detail: await MessageAsync(response, timeout.Token));
            }

            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            {
                return EquipmentReportResult.Of(Failure(response.StatusCode, token));
            }

            using var document = await ReadAsync(response, timeout.Token);
            if (document is null || ParseReport(document.RootElement) is not { } stored || stored.ItemId != report.ItemId)
            {
                LogMalformed(logger);
                return EquipmentReportResult.Of(EquipmentState.Unavailable);
            }

            return new EquipmentReportResult(EquipmentState.Linked, stored);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnavailable(logger, e.GetType().Name);
            return EquipmentReportResult.Of(EquipmentState.Unavailable);
        }
    }

    /// <summary>The request body: the kind, the note, whether to take the item out of use, and a link back to the handover.</summary>
    public static JsonObject Body(EquipmentReportRequest report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var source = new JsonObject
        {
            ["app"] = SuiteSettings.DefaultClientId,
            ["title"] = report.SourceTitle,
        };
        if (report.SourceUrl is { Length: > 0 } url)
        {
            source["url"] = url;
        }

        return new JsonObject
        {
            ["kind"] = report.Kind == EquipmentProblemKind.Missing ? "missing" : "broken",
            ["note"] = report.Note ?? "",
            ["maintenance"] = report.TakeOutOfUse,
            ["source"] = source,
        };
    }

    /// <summary>
    /// Checks the shape of a search answer (contract 1) and reads its items. Returns null when the answer as a whole is
    /// not a list of items; leaves out single items that do not fit, and reads at most <see cref="MaxItems"/>.
    /// </summary>
    public static IReadOnlyList<EquipmentItem>? ParseItems(JsonElement root)
    {
        if (!IsContract(root) || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<EquipmentItem>();
        foreach (var e in items.EnumerateArray().Take(MaxItems))
        {
            if (e.ValueKind != JsonValueKind.Object
                || Field(e, "id", 1, 80) is not { } id || !ValidRef(id)
                || Field(e, "assetTag", 1, EquipmentProblem.TagMaxLength) is not { } tag
                || Field(e, "name", 1, 200) is not { } name
                || Field(e, "status", 1, 20) is not { } status
                || Field(e, "availability", 1, 20) is not { } availability)
            {
                continue;
            }

            result.Add(new EquipmentItem(id, Clean(tag), Clean(name),
                Field(e, "category", 1, 200) is { } category ? Clean(category) : null,
                Field(e, "location", 0, 200) is { } location ? Clean(location) : "",
                Clean(status), Clean(availability), LinkUrl(e)));
        }

        return result;
    }

    /// <summary>
    /// Checks the shape of a report answer (contract 1) and reads the report's id and address and the item. Returns null
    /// when it is not a report or the report's address is not an http or https address.
    /// </summary>
    public static EquipmentReport? ParseReport(JsonElement root)
    {
        if (!IsContract(root)
            || !root.TryGetProperty("problem", out var problem) || problem.ValueKind != JsonValueKind.Object
            || Field(problem, "id", 1, 80) is not { } id || !ValidRef(id)
            || LinkUrl(problem) is not { } url
            || !problem.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object
            || Field(item, "id", 1, 80) is not { } itemId || !ValidRef(itemId)
            || Field(item, "assetTag", 1, EquipmentProblem.TagMaxLength) is not { } tag
            || Field(item, "name", 1, 200) is not { } name
            || Field(item, "status", 1, 20) is not { } status)
        {
            return null;
        }

        return new EquipmentReport(id, url, itemId, Clean(tag), Clean(name), Clean(status), LinkUrl(item));
    }

    /// <summary>An id such as a UUID: letters, digits and <c>_.:-</c>, at most 80 characters.</summary>
    public static bool ValidRef(string? value) => value is not null && RefPattern().IsMatch(value);

    /// <summary>An absolute http or https address of at most 500 characters.</summary>
    public static bool ValidUrl(string? value) =>
        value is { Length: > 0 and <= EquipmentProblem.UrlMaxLength } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>Whether a JWT access token names the client in its audience. False for anything that is not a JWT.</summary>
    public static bool HasAudience(string token, string clientId)
    {
        try
        {
            return new JsonWebTokenHandler().CanReadToken(token) && new JsonWebToken(token).Audiences.Contains(clientId, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is ArgumentException or SecurityTokenException)
        {
            return false;
        }
    }

    /// <summary>One line of plain text: control characters and runs of white space become single spaces.</summary>
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    public static string Limit(string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= max ? text : text[..max];
    }

    private HttpRequestMessage Request(HttpMethod method, string pathAndQuery, string token)
    {
        var request = new HttpRequestMessage(method, new Uri(suite.EquipmentUrl + pathAndQuery));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(Text.CurrentLanguage));
        return request;
    }

    /// <summary>What an error status means for the person.</summary>
    private EquipmentState Failure(HttpStatusCode status, string token)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized:
                // Keycloak puts an app into the token's audience only when the person has a role there, so a token
                // without Equipment Checkout in it means no role there; signing in again would not help.
                return HasAudience(token, App) ? EquipmentState.SignIn : EquipmentState.NoAccess;
            case HttpStatusCode.Forbidden:
                return EquipmentState.NoAccess;
            case HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed:
                return EquipmentState.Unsupported;
            default:
                LogUnexpected(logger, (int)status);
                return EquipmentState.Unavailable;
        }
    }

    /// <summary>The answer as JSON, or null when it is larger than the limit.</summary>
    private static async Task<JsonDocument?> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            return null;
        }

        await response.Content.LoadIntoBufferAsync(MaxResponseBytes, ct);
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
    }

    /// <summary>The <c>message</c> of an error answer (JSP-IT interoperability standard), as one line of plain text, or null.</summary>
    private static async Task<string?> MessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = await ReadAsync(response, ct);
            return document is not null && document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                && Clean(message.GetString()!) is { Length: > 0 } text
                    ? Limit(text, EquipmentProblem.ErrorDetailMaxLength)
                    : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    private static bool IsContract(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("contract", out var contract) && contract.ValueKind == JsonValueKind.Number
        && contract.TryGetInt32(out var version) && version == 1;

    /// <summary>A string property of the given length, or null.</summary>
    private static string? Field(JsonElement e, string name, int min, int max) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } s
        && s.Length >= min && s.Length <= max && (min == 0 || s.Trim().Length > 0)
            ? s
            : null;

    /// <summary>Only an absolute http or https address is linked; anything else is dropped.</summary>
    private static string? LinkUrl(JsonElement e) =>
        Field(e, "url", 1, EquipmentProblem.UrlMaxLength) is { } url && ValidUrl(url)
        && new Uri(url).AbsoluteUri is { Length: <= EquipmentProblem.UrlMaxLength } absolute
            ? absolute
            : null;

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,80}$")]
    private static partial Regex RefPattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Equipment Checkout refused the problem report with {Status}")]
    private static partial void LogRefused(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Equipment Checkout answered with {Status}")]
    private static partial void LogUnexpected(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Equipment Checkout's answer does not have the expected shape")]
    private static partial void LogMalformed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Equipment Checkout is not reachable: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string reason);
}
