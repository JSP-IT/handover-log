using System.Collections.Concurrent;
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

namespace HandoverLog.Suite;

/// <summary>What came of a call to an app that takes tasks.</summary>
public enum TaskCallState
{
    /// <summary>The app answered as expected.</summary>
    Ok,

    /// <summary>The person must sign in again: the session has no usable tokens, or the app refused the token.</summary>
    SignIn,

    /// <summary>The person has no role in the app, or no role that may add tasks there.</summary>
    NoAccess,

    /// <summary>The app's version does not offer the task endpoints (404 or 405 where they should be).</summary>
    Unsupported,

    /// <summary>The app did not answer in time, or answered something else than expected. Nothing is lost.</summary>
    Unavailable,

    /// <summary>The chosen target no longer exists in the app.</summary>
    NotFound,

    /// <summary>No configured address answers as the app.</summary>
    UnknownApp,
}

/// <summary>A place in another app where a task can go, such as "New one-off checklist".</summary>
public sealed record TaskTarget(string Id, string Title, string Detail);

/// <summary>One configured app and its targets. <paramref name="App"/> is null when the app did not tell its id.</summary>
/// <param name="App"></param>
/// <param name="Name"></param>
/// <param name="State"></param>
/// <param name="Targets"></param>
public sealed record TaskSource(string? App, string Name, TaskCallState State, IReadOnlyList<TaskTarget> Targets);

/// <summary>Every configured app's targets. <paramref name="SignIn"/>: the person must sign in again first.</summary>
/// <param name="SignIn"></param>
/// <param name="Sources"></param>
public sealed record TaskTargets(bool SignIn, IReadOnlyList<TaskSource> Sources);

/// <summary>What is sent: the target and the task's text, due date, person and a link back to the handover.</summary>
public sealed record TaskRequest(string Target, string Title, string Detail, DateOnly? Due, string? Assignee, string SourceTitle, string SourceUrl);

/// <summary>The task the other app created (or had created already for the same key).</summary>
/// <param name="Id">The task's id there (letters, digits and <c>_.:-</c>, at most 80 characters).</param>
/// <param name="Url">An http or https address of the task, or null.</param>
/// <param name="Title">The task's title there, as one line of plain text, or null.</param>
public sealed record CreatedTask(string Id, string? Url, string? Title);

public sealed record TaskSendResult(TaskCallState State, CreatedTask? Task = null, string? AppName = null);

/// <summary>A task's status in the other app: "open", "done" or "cancelled", and when it was done.</summary>
public sealed record TaskStatusInfo(string Status, DateTime? DoneUtc);

public sealed record TaskStatusResult(TaskCallState State, IReadOnlyDictionary<string, TaskStatusInfo> Tasks);

/// <summary>
/// Sends follow-ups as tasks to the apps of JSP-IT Business Suite that take them (SUITE_TASK_URLS, such as Business
/// Checklists and Employee Onboarding) through their task endpoints: <c>GET /api/suite/tasks/targets</c>,
/// <c>POST /api/suite/tasks</c> and <c>GET /api/suite/tasks?ids=</c>. Every call is made from the server with the
/// signed-in person's own access token, so each app applies the person's own role. The answers are untrusted input:
/// their shape is checked, text is kept as plain text and only http and https addresses are linked.
/// </summary>
public sealed partial class SuiteTaskClient(SuiteSettings suite, SuiteTokenStore tokens, IHttpClientFactory httpClients,
    ILogger<SuiteTaskClient> logger)
{
    /// <summary>The named HTTP client for calls to the apps that take tasks.</summary>
    public const string HttpClientName = "suite-tasks";

    public const string Path = "/api/suite/tasks";

    /// <summary>The most targets read from one app.</summary>
    public const int MaxTargets = 100;

    /// <summary>The most task ids in one status request, as the contract allows.</summary>
    public const int StatusBatch = 50;

    public const int TitleMaxLength = 160;
    public const int DetailMaxLength = 2000;
    public const int SourceTitleMaxLength = 200;

    private const int MaxResponseBytes = 1024 * 1024;

    /// <summary>The apps that take tasks, by id, with the short host names the suite gives them.</summary>
    private static readonly (string Id, string Host, string Name)[] KnownApps =
    [
        ("business-checklists", "checklists", "Business Checklists"),
        ("employee-onboarding", "onboarding", "Employee Onboarding"),
    ];

    /// <summary>Which configured address answered as which app, learned from the targets answers.</summary>
    private readonly ConcurrentDictionary<string, string> appUrls = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, string> names = new(StringComparer.Ordinal);

    /// <summary>The integration is available: SUITE_TASK_URLS is set and single sign-on is on.</summary>
    public bool Enabled => suite.TasksEnabled;

    /// <summary>Asks every configured app, in parallel, where the person can send a task. One app failing hides nothing else.</summary>
    public async Task<TaskTargets> TargetsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Enabled)
        {
            return new TaskTargets(false, []);
        }

        var token = await tokens.AccessTokenAsync(user, ct);
        if (token is null)
        {
            return new TaskTargets(true, []);
        }

        var answers = await Task.WhenAll(suite.TaskUrls.Select(url => TargetsOfAsync(url, token, ct)));
        return new TaskTargets(answers.Any(a => a.State == TaskCallState.SignIn), [.. answers.Where(a => a.State != TaskCallState.SignIn)]);
    }

    /// <summary>
    /// Creates the task in the app <paramref name="app"/> with the idempotency key: the same key gives the task created
    /// the first time. A 404 with the error <c>not_found</c> means that the target is gone.
    /// </summary>
    public async Task<TaskSendResult> SendAsync(ClaimsPrincipal user, string app, TaskRequest request, string idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(request);
        if (!Enabled)
        {
            return new TaskSendResult(TaskCallState.Unsupported);
        }

        var token = await tokens.AccessTokenAsync(user, ct);
        if (token is null)
        {
            return new TaskSendResult(TaskCallState.SignIn);
        }

        if (await BaseUrlAsync(user, app, ct) is not { } baseUrl)
        {
            return new TaskSendResult(TaskCallState.UnknownApp);
        }

        using var message = Request(HttpMethod.Post, baseUrl + Path, token);
        message.Content = new StringContent(Body(request).ToJsonString(), Encoding.UTF8, "application/json");
        message.Headers.Add("Idempotency-Key", idempotencyKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SuiteTokenStore.CallTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // A 404 with the error not_found is an unknown target; any other 404 is a version without the endpoint.
                return new TaskSendResult(await IsNotFoundErrorAsync(response, timeout.Token) ? TaskCallState.NotFound : TaskCallState.Unsupported);
            }

            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            {
                return new TaskSendResult(Failure(response.StatusCode, token, app));
            }

            using var document = await ReadAsync(response, timeout.Token);
            if (document is null || ParseTask(document.RootElement, app) is not { } task)
            {
                LogMalformed(logger, app);
                return new TaskSendResult(TaskCallState.Unavailable);
            }

            return new TaskSendResult(TaskCallState.Ok, task, NameOf(app));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnavailable(logger, app, e.GetType().Name);
            return new TaskSendResult(TaskCallState.Unavailable);
        }
    }

    /// <summary>
    /// How the tasks <paramref name="ids"/> (at most <see cref="StatusBatch"/>) of the app are doing. Tasks the app no
    /// longer shows to the person are left out of the answer.
    /// </summary>
    public async Task<TaskStatusResult> StatusAsync(ClaimsPrincipal user, string app, IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(ids);
        var empty = new Dictionary<string, TaskStatusInfo>(StringComparer.Ordinal);
        var wanted = ids.Where(EquipmentCheckout.ValidRef).Distinct(StringComparer.Ordinal).Take(StatusBatch).ToList();
        if (!Enabled || wanted.Count == 0)
        {
            return new TaskStatusResult(TaskCallState.Unsupported, empty);
        }

        var token = await tokens.AccessTokenAsync(user, ct);
        if (token is null)
        {
            return new TaskStatusResult(TaskCallState.SignIn, empty);
        }

        if (await BaseUrlAsync(user, app, ct) is not { } baseUrl)
        {
            return new TaskStatusResult(TaskCallState.UnknownApp, empty);
        }

        using var message = Request(HttpMethod.Get, $"{baseUrl}{Path}?ids={Uri.EscapeDataString(string.Join(',', wanted))}", token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SuiteTokenStore.CallTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new TaskStatusResult(Failure(response.StatusCode, token, app), empty);
            }

            using var document = await ReadAsync(response, timeout.Token);
            if (document is null || ParseStatuses(document.RootElement, app) is not { } tasks)
            {
                LogMalformed(logger, app);
                return new TaskStatusResult(TaskCallState.Unavailable, empty);
            }

            return new TaskStatusResult(TaskCallState.Ok, tasks);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnavailable(logger, app, e.GetType().Name);
            return new TaskStatusResult(TaskCallState.Unavailable, empty);
        }
    }

    /// <summary>The request body of <c>POST /api/suite/tasks</c>.</summary>
    public static JsonObject Body(TaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new JsonObject
        {
            ["target"] = request.Target,
            ["title"] = request.Title,
            ["detail"] = request.Detail,
            ["due"] = request.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["assignee"] = request.Assignee,
            ["source"] = new JsonObject
            {
                ["app"] = SuiteSettings.DefaultClientId,
                ["title"] = request.SourceTitle,
                ["url"] = request.SourceUrl,
            },
        };
    }

    /// <summary>
    /// Reads a targets answer (contract 1): the app's id and name and its targets. Null when the answer as a whole does
    /// not fit; targets that do not fit are left out, and at most <see cref="MaxTargets"/> are read.
    /// </summary>
    public static (string App, string? Name, IReadOnlyList<TaskTarget> Targets)? ParseTargets(JsonElement root)
    {
        if (!IsContract(root) || Field(root, "app", 1, 40) is not { } app || !AppPattern().IsMatch(app)
            || !root.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TaskTarget>();
        foreach (var t in targets.EnumerateArray().Take(MaxTargets))
        {
            if (t.ValueKind != JsonValueKind.Object || Field(t, "id", 1, 80) is not { } id || !EquipmentCheckout.ValidRef(id) || seen.Contains(id)
                || Field(t, "title", 1, 300) is not { } title || EquipmentCheckout.Clean(title) is not { Length: > 0 } cleanTitle)
            {
                continue;
            }

            var detail = "";
            if (t.TryGetProperty("detail", out var detailValue) && detailValue.ValueKind != JsonValueKind.Null)
            {
                if (Field(t, "detail", 0, 500) is not { } text)
                {
                    continue;
                }

                detail = EquipmentCheckout.Clean(text);
            }

            seen.Add(id);
            result.Add(new TaskTarget(id, cleanTitle, detail));
        }

        var name = Field(root, "name", 1, 100) is { } given && EquipmentCheckout.Clean(given) is { Length: > 0 } clean ? clean : null;
        return (app, name, result);
    }

    /// <summary>Reads the created task of a task answer (contract 1, from the app <paramref name="app"/>); null when it does not fit.</summary>
    public static CreatedTask? ParseTask(JsonElement root, string app)
    {
        if (!IsContract(root) || Field(root, "app", 1, 40) != app
            || !root.TryGetProperty("task", out var task) || task.ValueKind != JsonValueKind.Object
            || !task.TryGetProperty("id", out var idValue))
        {
            return null;
        }

        var id = idValue.ValueKind switch
        {
            JsonValueKind.String => idValue.GetString(),
            JsonValueKind.Number when idValue.TryGetInt64(out var number) => number.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        if (!EquipmentCheckout.ValidRef(id))
        {
            return null;
        }

        var url = Field(task, "url", 1, FollowUpTask.UrlMaxLength) is { } link && EquipmentCheckout.ValidUrl(link) ? new Uri(link).AbsoluteUri : null;
        var title = Field(task, "title", 1, 300) is { } text && EquipmentCheckout.Clean(text) is { Length: > 0 } clean
            ? EquipmentCheckout.Limit(clean, FollowUpTask.TitleMaxLength)
            : null;
        return new CreatedTask(id!, url is { Length: <= FollowUpTask.UrlMaxLength } ? url : null, title);
    }

    /// <summary>
    /// Reads a task status answer (contract 1, from the app <paramref name="app"/>); null when it does not fit. Tasks
    /// that do not fit are left out; the time a task was done is kept only for a done task, in UTC.
    /// </summary>
    public static IReadOnlyDictionary<string, TaskStatusInfo>? ParseStatuses(JsonElement root, string app)
    {
        if (!IsContract(root) || Field(root, "app", 1, 40) != app
            || !root.TryGetProperty("tasks", out var tasks) || tasks.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new Dictionary<string, TaskStatusInfo>(StringComparer.Ordinal);
        foreach (var t in tasks.EnumerateArray().Take(StatusBatch))
        {
            if (t.ValueKind != JsonValueKind.Object || Field(t, "id", 1, 80) is not { } id || !EquipmentCheckout.ValidRef(id) || result.ContainsKey(id)
                || Field(t, "status", 1, 20) is not { } status || status is not (FollowUpTask.Open or FollowUpTask.Done or FollowUpTask.Cancelled))
            {
                continue;
            }

            DateTime? doneUtc = status == FollowUpTask.Done && Field(t, "doneAt", 20, 40) is { } doneAt && Rfc3339().IsMatch(doneAt)
                && DateTimeOffset.TryParse(doneAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed.UtcDateTime
                    : null;
            result[id] = new TaskStatusInfo(status, doneUtc);
        }

        return result;
    }

    /// <summary>A name for a configured address before (or without) its answer: the JSP-IT app its host names, else the host.</summary>
    public static string NameForUrl(string baseUrl) => KnownAppForUrl(baseUrl)?.Name ?? new Uri(baseUrl).Host;

    /// <summary>Shortens text to <paramref name="max"/> characters, ending with an ellipsis when it was longer.</summary>
    public static string Shorten(string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }

    private static (string Id, string Host, string Name)? KnownAppForUrl(string baseUrl)
    {
        var host = new Uri(baseUrl).Host;
        var label = host.Split('.')[0];
        foreach (var known in KnownApps)
        {
            if (label == known.Id || label == known.Host || host.StartsWith(known.Id + "-", StringComparison.Ordinal))
            {
                return known;
            }
        }

        return null;
    }

    private async Task<TaskSource> TargetsOfAsync(string baseUrl, string token, CancellationToken ct)
    {
        var fallback = NameForUrl(baseUrl);
        using var message = Request(HttpMethod.Get, baseUrl + Path + "/targets", token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SuiteTokenStore.CallTimeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new TaskSource(null, fallback, Failure(response.StatusCode, token, KnownAppForUrl(baseUrl)?.Id), []);
            }

            using var document = await ReadAsync(response, timeout.Token);
            if (document is null || ParseTargets(document.RootElement) is not { } parsed)
            {
                LogMalformed(logger, fallback);
                return new TaskSource(null, fallback, TaskCallState.Unavailable, []);
            }

            // The first address that answers as an app is that app; another address that claims to be it is left out.
            var known = appUrls.GetOrAdd(parsed.App, baseUrl);
            if (!string.Equals(known, baseUrl, StringComparison.Ordinal))
            {
                LogDuplicate(logger, parsed.App);
                return new TaskSource(null, fallback, TaskCallState.Unsupported, []);
            }

            var name = parsed.Name ?? KnownName(parsed.App) ?? parsed.App;
            names[parsed.App] = name;
            return new TaskSource(parsed.App, name, TaskCallState.Ok, parsed.Targets);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnavailable(logger, fallback, e.GetType().Name);
            return new TaskSource(null, fallback, TaskCallState.Unavailable, []);
        }
    }

    /// <summary>The address of the app, learned from the targets answers; asks the apps first when it is not known yet.</summary>
    private async Task<string?> BaseUrlAsync(ClaimsPrincipal user, string app, CancellationToken ct)
    {
        if (!appUrls.ContainsKey(app))
        {
            await TargetsAsync(user, ct);
        }

        return appUrls.TryGetValue(app, out var url) ? url : null;
    }

    private string NameOf(string app) => names.TryGetValue(app, out var name) ? name : KnownName(app) ?? app;

    private static string? KnownName(string app)
    {
        foreach (var known in KnownApps)
        {
            if (known.Id == app)
            {
                return known.Name;
            }
        }

        return null;
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(Text.CurrentLanguage));
        return request;
    }

    /// <summary>What an error status means for the person.</summary>
    private TaskCallState Failure(HttpStatusCode status, string token, string? app)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized:
                // Keycloak puts an app into the token's audience only when the person has a role there, so a token
                // without the app in it means no role there; signing in again would not help.
                return app is not null && !EquipmentCheckout.HasAudience(token, app) ? TaskCallState.NoAccess : TaskCallState.SignIn;
            case HttpStatusCode.Forbidden:
                return TaskCallState.NoAccess;
            case HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed:
                return TaskCallState.Unsupported;
            default:
                LogUnexpected(logger, app ?? "?", (int)status);
                return TaskCallState.Unavailable;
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

    /// <summary>Whether an error answer is <c>{"error": "not_found", …}</c>.</summary>
    private static async Task<bool> IsNotFoundErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = await ReadAsync(response, ct);
            return document is { RootElement.ValueKind: JsonValueKind.Object } && Field(document.RootElement, "error", 1, 40) == "not_found";
        }
        catch (JsonException)
        {
            return false;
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

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex AppPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,9})?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex Rfc3339();

    [LoggerMessage(Level = LogLevel.Warning, Message = "{App} answered the task call with {Status}")]
    private static partial void LogUnexpected(ILogger logger, string app, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{App}'s answer to the task call does not have the expected shape")]
    private static partial void LogMalformed(ILogger logger, string app);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{App} is not reachable for tasks: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string app, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Two addresses of SUITE_TASK_URLS answer as {App}; the second is left out")]
    private static partial void LogDuplicate(ILogger logger, string app);
}
