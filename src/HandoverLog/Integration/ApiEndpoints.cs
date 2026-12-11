using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Integration;

/// <summary>Who calls the API: an integration with an API key, or a person with an access token of single sign-on.</summary>
public sealed record ApiCaller(Actor Actor, string Client, ApiScopes Scopes, string Language);

/// <summary>
/// The versioned integration API, <c>/api/v1</c> (see docs/api.md and the OpenAPI document at
/// <c>/api/v1/openapi.json</c>): teams and templates, handovers and follow-ups for checklist apps, and a calendar feed of
/// shifts and due dates for business calendars. Callers authenticate with <c>Authorization: Bearer</c> and an API key
/// (<c>hlk_…</c>) or, with single sign-on, a person's access token. Errors are <c>{"error", "message"}</c>, lists are
/// <c>{"items", "nextCursor"}</c>, and POST requests accept <c>Idempotency-Key</c>.
/// </summary>
public static class ApiEndpoints
{
    public const string Prefix = "/api/v1";
    public const int MaxBodyBytes = 1024 * 1024;
    public const int MaxCalendarDays = 92;

    private static readonly JsonSerializerOptions Input = new(JsonSerializerDefaults.Web);

    public static void MapApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(Prefix).AllowAnonymous().DisableAntiforgery();

        api.MapGet("/openapi.json", () =>
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HandoverLog.openapi.json")
                ?? throw new InvalidOperationException("The OpenAPI document is missing.");
            return Results.Stream(stream, "application/json");
        });

        api.MapGet("/teams", async (HttpContext http, HandoverService handovers, SettingsService settings, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            var zone = settings.Current.Settings.TimeZoneId;
            var teams = await handovers.VisibleTeamsAsync(caller.Actor, ct);
            return Ok(new ApiList<ApiTeam>([.. teams.Select(t => new ApiTeam(t.Uid, t.Name, t.Description, t.TimeZoneId ?? zone, t.IsActive,
                [.. t.WorkAreas.OrderBy(a => a.Name, StringComparer.CurrentCulture).Select(a => new ApiWorkArea(a.Uid, a.Name, a.IsActive))]))], null));
        });

        api.MapGet("/templates", async (HttpContext http, IDbContextFactory<HandoverDbContext> dbFactory, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var teams = await Access.VisibleTeamsAsync(db, caller.Actor, ct);
            var query = db.Templates.AsNoTracking().Include(t => t.Team).Include(t => t.Sections).Where(t => t.IsActive);
            if (teams is not null)
            {
                query = query.Where(t => t.TeamId == null || teams.Contains(t.TeamId.Value));
            }
            var templates = await query.OrderBy(t => t.Name).ToListAsync(ct);
            return Ok(new ApiList<ApiTemplate>([.. templates.Select(t => new ApiTemplate(t.Uid, t.Name, t.Description,
                t.Team is null ? null : Representations.Team(t.Team),
                [.. t.Sections.OrderBy(s => s.SortOrder).Select(s => new ApiTemplateSection(s.Title, ApiNames.Kind(s.Kind), s.Guidance, s.Required, s.ItemList))]))], null));
        });

        api.MapGet("/handovers", async (HttpContext http, HandoverService handovers, IDbContextFactory<HandoverDbContext> dbFactory, SuiteSettings suite,
            Guid? team, string? status, string? from, string? to, string? q, int? limit, string? cursor, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            HandoverStatus? wanted = null;
            if (status is not null && (wanted = ApiNames.ParseStatus(status)) is null)
            {
                return Invalid(caller, "status must be draft, submitted or acknowledged.");
            }
            if (!TryDate(from, out var first) || !TryDate(to, out var last))
            {
                return Invalid(caller, "from and to must be dates in the form YYYY-MM-DD.");
            }
            if (!TryLimit(limit, out var take) || !Cursor.TryRead(cursor, out var after))
            {
                return Invalid(caller, "limit must be 1 to 100, and cursor must come from nextCursor.");
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            int? teamId = null;
            if (team is { } teamUid)
            {
                teamId = await db.Teams.Where(t => t.Uid == teamUid).Select(t => (int?)t.Id).SingleOrDefaultAsync(ct) ?? -1;
            }
            var filtered = await handovers.FilterAsync(db, caller.Actor, new HistoryQuery { TeamId = teamId, Status = wanted, From = first, To = last, Text = q }, ct);
            if (after is { } c)
            {
                filtered = filtered.Where(h => h.ShiftEndUtc < c.At || (h.ShiftEndUtc == c.At && h.Id < c.Id));
            }
            var page = await filtered.Include(h => h.Team).Include(h => h.WorkArea)
                .OrderByDescending(h => h.ShiftEndUtc).ThenByDescending(h => h.Id).Take(take + 1).ToListAsync(ct);
            var next = page.Count > take ? Cursor.Write(page[take - 1].ShiftEndUtc, page[take - 1].Id) : null;
            return Ok(new ApiList<HandoverRef>([.. page.Take(take).Select(h => Representations.Handover(h, suite.PublicUrl))], next));
        });

        api.MapGet("/handovers/{id:guid}", async (HttpContext http, Guid id, HandoverService handovers, IDbContextFactory<HandoverDbContext> dbFactory,
            SuiteSettings suite, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            var handover = await LoadAsync(handovers, dbFactory, caller.Actor, id, ct);
            if (handover is null)
            {
                return Error(caller, StatusCodes.Status404NotFound, "not_found", "error.api_not_found");
            }
            http.Response.Headers.ETag = Tag(handover.Version);
            return Ok(Detail(handover, suite.PublicUrl));
        });

        api.MapPost("/handovers", async (HttpContext http, HandoverService handovers, IDbContextFactory<HandoverDbContext> dbFactory, SuiteSettings suite,
            IdempotencyStore idempotency, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Write, ct);
            if (caller is null)
            {
                return error;
            }
            return await WithIdempotencyAsync(http, caller, idempotency, async body =>
            {
                ApiHandoverInput? input;
                try
                {
                    input = JsonSerializer.Deserialize<ApiHandoverInput>(body, Input);
                }
                catch (JsonException e)
                {
                    return Problem(caller, StatusCodes.Status400BadRequest, "invalid_json", "error.api_json", e.Message);
                }
                if (input is null)
                {
                    return Problem(caller, StatusCodes.Status400BadRequest, "invalid_json", "error.api_json");
                }

                var (form, refusal) = await FormAsync(dbFactory, caller, input, ct);
                if (form is null)
                {
                    return refusal!.Value;
                }
                var created = await handovers.CreateAsync(caller.Actor, form, submit: true, ct);
                var handover = await LoadAsync(handovers, dbFactory, caller.Actor, created.Uid, ct);
                var detail = Detail(handover!, suite.PublicUrl);
                return (StatusCodes.Status201Created, detail, $"{Prefix}/handovers/{created.Uid}");
            }, ct);
        });

        api.MapGet("/follow-ups", async (HttpContext http, IDbContextFactory<HandoverDbContext> dbFactory, Guid? team, string? status, string? dueBy,
            int? limit, string? cursor, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            FollowUpStatus? wanted = FollowUpStatus.Open;
            if (status is "all")
            {
                wanted = null;
            }
            else if (status is not null && (wanted = ApiNames.ParseFollowUpStatus(status)) is null)
            {
                return Invalid(caller, "status must be open, done, cancelled or all.");
            }
            if (!TryDate(dueBy, out var due) || !TryLimit(limit, out var take) || !Cursor.TryRead(cursor, out var after))
            {
                return Invalid(caller, "dueBy must be a date in the form YYYY-MM-DD, limit 1 to 100, and cursor must come from nextCursor.");
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var teams = await Access.VisibleTeamsAsync(db, caller.Actor, ct);
            var query = db.FollowUps.AsNoTracking().Include(f => f.Handover).Where(f => f.Handover.Status != HandoverStatus.Draft);
            if (teams is not null)
            {
                query = query.Where(f => teams.Contains(f.Handover.TeamId));
            }
            if (team is { } teamUid)
            {
                query = query.Where(f => f.Handover.Team.Uid == teamUid);
            }
            if (wanted is { } s)
            {
                query = query.Where(f => f.Status == s);
            }
            if (due is { } d)
            {
                query = query.Where(f => f.DueDate != null && f.DueDate <= d);
            }
            if (after is { } c)
            {
                query = query.Where(f => f.Id > c.Id);
            }
            var page = await query.OrderBy(f => f.Id).Take(take + 1).ToListAsync(ct);
            var next = page.Count > take ? Cursor.Write(DateTime.UnixEpoch, page[take - 1].Id) : null;
            return Ok(new ApiList<FollowUpRef>([.. page.Take(take).Select(f => Representations.FollowUp(f, f.Handover))], next));
        });

        api.MapPost("/follow-ups/{id:guid}/complete", async (HttpContext http, Guid id, HandoverService handovers,
            IDbContextFactory<HandoverDbContext> dbFactory, IdempotencyStore idempotency, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Write, ct);
            if (caller is null)
            {
                return error;
            }
            return await WithIdempotencyAsync(http, caller, idempotency, async body =>
            {
                ApiCompleteInput? input = null;
                if (body.Length > 0)
                {
                    try
                    {
                        input = JsonSerializer.Deserialize<ApiCompleteInput>(body, Input);
                    }
                    catch (JsonException e)
                    {
                        return Problem(caller, StatusCodes.Status400BadRequest, "invalid_json", "error.api_json", e.Message);
                    }
                }
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var followUpId = await db.FollowUps.Where(f => f.Uid == id).Select(f => (int?)f.Id).SingleOrDefaultAsync(ct);
                if (followUpId is null)
                {
                    return Problem(caller, StatusCodes.Status404NotFound, "not_found", "error.api_not_found");
                }
                await handovers.CompleteFollowUpIfMatchAsync(caller.Actor, followUpId.Value, input?.Note, IfMatch(http.Request), ct);
                var followUp = await db.FollowUps.AsNoTracking().Include(f => f.Handover).SingleAsync(f => f.Id == followUpId, ct);
                return (StatusCodes.Status200OK, Representations.FollowUp(followUp, followUp.Handover), null);
            }, ct);
        });

        api.MapGet("/calendar", async (HttpContext http, IDbContextFactory<HandoverDbContext> dbFactory, SettingsService settings, SuiteSettings suite,
            TimeProvider time, string? from, string? to, string? tz, Guid? team, CancellationToken ct) =>
        {
            var (caller, error) = await AuthenticateAsync(http, ApiScopes.Read, ct);
            if (caller is null)
            {
                return error;
            }
            if (!TryDate(from, out var first) || !TryDate(to, out var last) || first is null || last is null || last < first
                || last.Value.DayNumber - first.Value.DayNumber + 1 > MaxCalendarDays)
            {
                return Invalid(caller, $"from and to are required dates in the form YYYY-MM-DD, at most {MaxCalendarDays} days apart.");
            }
            if (SuiteFeed.ClockFor(tz, settings.Clock, time) is not { } clock)
            {
                return Invalid(caller, SuiteFeed.ZoneProblem);
            }
            var start = clock.DayRange(first.Value).Start;
            var end = clock.DayRange(last.Value).End;

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var teams = await Access.VisibleTeamsAsync(db, caller.Actor, ct);
            var shifts = db.Handovers.AsNoTracking().Include(h => h.Team)
                .Where(h => h.Status != HandoverStatus.Draft && h.ShiftStartUtc < end && h.ShiftEndUtc > start);
            var due = db.FollowUps.AsNoTracking().Include(f => f.Handover).ThenInclude(h => h.Team)
                .Where(f => f.Status == FollowUpStatus.Open && f.Handover.Status != HandoverStatus.Draft && f.DueDate >= first && f.DueDate <= last);
            if (teams is not null)
            {
                shifts = shifts.Where(h => teams.Contains(h.TeamId));
                due = due.Where(f => teams.Contains(f.Handover.TeamId));
            }
            if (team is { } teamUid)
            {
                shifts = shifts.Where(h => h.Team.Uid == teamUid);
                due = due.Where(f => f.Handover.Team.Uid == teamUid);
            }
            var items = (await shifts.OrderBy(h => h.ShiftStartUtc).ThenBy(h => h.Id).Take(1000).ToListAsync(ct))
                .Select(h => (At: h.ShiftStartUtc, Item: new ApiCalendarItem($"handover:{h.Uid}", "shift", h.Title, Representations.Team(h.Team),
                    h.ShiftStartUtc, h.ShiftEndUtc, null, Representations.Name(h.Status), Representations.Name(h.Priority), h.Uid,
                    Representations.Link(suite.PublicUrl, h))))
                .Concat((await due.OrderBy(f => f.DueDate).ThenBy(f => f.Id).Take(1000).ToListAsync(ct))
                    .Select(f => (At: clock.DayRange(f.DueDate!.Value).Start, Item: new ApiCalendarItem($"followup:{f.Uid}", "followup_due", f.Title,
                        Representations.Team(f.Handover.Team), null, null, f.DueDate, Representations.Name(f.Status), Representations.Name(f.Priority),
                        f.Handover.Uid, Representations.Link(suite.PublicUrl, f.Handover)))))
                .OrderBy(x => x.At).ThenBy(x => x.Item.Id, StringComparer.Ordinal).Select(x => x.Item).ToList();
            return Ok(new ApiList<ApiCalendarItem>(items, null));
        });

        // Anything else under /api/v1 is a JSON 404, not a page.
        api.Map("/{**rest}", (HttpContext http) =>
        {
            DisableStatusPages(http);
            var language = SingleSignOn.Language(http.Request.Headers.AcceptLanguage.ToString(), "en");
            return Results.Json(new ApiError("not_found", Text.Get(language, "error.api_not_found")), Representations.Json,
                statusCode: StatusCodes.Status404NotFound);
        });
    }

    /// <summary>
    /// Authenticates the caller of the API and checks the scope: an API key (<c>Bearer hlk_…</c>), or with single sign-on
    /// a person's access token for this app. Answers 401 with <c>WWW-Authenticate</c>, or 403 for a missing scope.
    /// </summary>
    public static async Task<(ApiCaller? Caller, IResult Error)> AuthenticateAsync(HttpContext http, ApiScopes needed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        DisableStatusPages(http);
        http.Response.Headers.CacheControl = "no-store";
        var services = http.RequestServices;
        var configuration = services.GetRequiredService<IConfiguration>();
        var language = SingleSignOn.Language(http.Request.Headers.AcceptLanguage.ToString(), configuration["App:DefaultLanguage"] ?? "fi");
        var anonymous = new ApiCaller(Actor.System, "", ApiScopes.None, language);

        var header = http.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            return (null, Error(anonymous, StatusCodes.Status401Unauthorized, "unauthorized", "error.api_unauthorized"));
        }
        var token = header["Bearer ".Length..].Trim();

        ApiCaller caller;
        if (token.StartsWith(IntegrationService.KeyPrefix, StringComparison.Ordinal))
        {
            var dbFactory = services.GetRequiredService<IDbContextFactory<HandoverDbContext>>();
            var hash = IntegrationService.Hash(token);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var key = await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Hash == hash, ct);
            if (key is null || key.RevokedUtc is not null)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                return (null, Error(anonymous, StatusCodes.Status401Unauthorized, "invalid_token", "error.api_invalid_token"));
            }
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            if (key.LastUsedUtc is null || key.LastUsedUtc < now.AddMinutes(-1))
            {
                await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedUtc, now), ct);
            }
            caller = new ApiCaller(Actor.Integration("API key: " + key.Name), $"key:{key.Id}", key.Scopes, language);
        }
        else
        {
            var suite = services.GetRequiredService<SuiteSettings>();
            if (!suite.Enabled)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                return (null, Error(anonymous, StatusCodes.Status401Unauthorized, "invalid_token", "error.api_invalid_token"));
            }
            var result = await http.AuthenticateAsync(SingleSignOn.BearerScheme);
            if (!result.Succeeded)
            {
                if (result.Failure is not null && SingleSignOn.IsUnavailable(result.Failure))
                {
                    return (null, Error(anonymous, StatusCodes.Status503ServiceUnavailable, "unavailable", "error.api_unavailable"));
                }
                http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                return (null, Error(anonymous, StatusCodes.Status401Unauthorized, "invalid_token", "error.api_invalid_token"));
            }
            var identity = SsoIdentity.FromClaims(result.Principal, suite.ClientId);
            if (identity is null)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                return (null, Error(anonymous, StatusCodes.Status401Unauthorized, "invalid_token", "error.api_invalid_token"));
            }
            var (user, _, _) = await SingleSignOn.ResolveAsync(services.GetRequiredService<AccountService>(), identity, language, signIn: false, ct);
            if (user is null)
            {
                return (null, Error(anonymous, StatusCodes.Status403Forbidden, "forbidden", "error.api_no_access"));
            }
            caller = new ApiCaller(Actor.For(user), $"user:{user.Id}", ApiScopes.Read | ApiScopes.Write, language);
        }

        if ((caller.Scopes & needed) != needed)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
            return (null, Error(caller, StatusCodes.Status403Forbidden, "insufficient_scope", "error.api_scope"));
        }
        return (caller, Results.Empty);
    }

    /// <summary>
    /// Runs a POST with the request's <c>Idempotency-Key</c>, if it has one: a repeat of the same request answers what
    /// the first one answered (201 becomes 200) without doing the work again, the key with another body gives 422, and a
    /// key whose first request is still running gives 409. Refusals of the handover rules are answered as errors.
    /// </summary>
    private static async Task<IResult> WithIdempotencyAsync(HttpContext http, ApiCaller caller, IdempotencyStore store,
        Func<byte[], Task<(int Status, object Body, string? Location)>> work, CancellationToken ct)
    {
        byte[] body;
        using (var buffer = new MemoryStream())
        {
            var limited = new byte[81920];
            int read;
            while ((read = await http.Request.Body.ReadAsync(limited, ct)) > 0)
            {
                if (buffer.Length + read > MaxBodyBytes)
                {
                    return Error(caller, StatusCodes.Status413PayloadTooLarge, "too_large", "error.api_too_large");
                }
                buffer.Write(limited, 0, read);
            }
            body = buffer.ToArray();
        }

        var key = http.Request.Headers["Idempotency-Key"].ToString();
        IdempotencyStart? started = null;
        if (key.Length > 0)
        {
            if (!IdempotencyStore.KeyPattern().IsMatch(key))
            {
                return Error(caller, StatusCodes.Status400BadRequest, "idempotency_key_invalid", "error.idempotency_key_invalid");
            }
            started = await store.BeginAsync(caller.Client, key, IdempotencyStore.RequestHash(http.Request.Method, http.Request.Path, body), ct);
            switch (started.State)
            {
                case IdempotencyState.Replay:
                    http.Response.Headers["Idempotent-Replayed"] = "true";
                    SetVersionTag(http, started.StatusCode, started.Response);
                    return Results.Content(started.Response, "application/json", Encoding.UTF8,
                        started.StatusCode == StatusCodes.Status201Created ? StatusCodes.Status200OK : started.StatusCode);
                case IdempotencyState.Reused:
                    return Error(caller, StatusCodes.Status422UnprocessableEntity, "idempotency_key_reused", "error.idempotency_key_reused");
                case IdempotencyState.InUse:
                    return Error(caller, StatusCodes.Status409Conflict, "idempotency_key_in_use", "error.idempotency_key_in_use");
            }
        }

        (int Status, object Body, string? Location) outcome;
        try
        {
            outcome = await work(body);
        }
        catch (HandoverException e)
        {
            outcome = Refused(caller, e);
        }
        catch
        {
            if (started is not null)
            {
                await store.AbandonAsync(started.RecordId);
            }
            throw;
        }

        var json = JsonSerializer.Serialize(outcome.Body, outcome.Body.GetType(), Representations.Json);
        if (started is not null)
        {
            await store.CompleteAsync(started.RecordId, outcome.Status, json, CancellationToken.None);
        }
        if (outcome.Location is not null)
        {
            http.Response.Headers.Location = outcome.Location;
        }
        SetVersionTag(http, outcome.Status, json);
        return Results.Content(json, "application/json", Encoding.UTF8, outcome.Status);
    }

    /// <summary>The entity tag of a resource's version: the version in quotes, such as <c>"3"</c>.</summary>
    public static string Tag(int version) => "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary>
    /// The request's <c>If-Match</c> as a check of a version: null without the header, any version for <c>*</c>,
    /// otherwise the versions whose tag (<see cref="Tag"/>) is listed. The comparison is strong, so a weak tag
    /// (<c>W/"3"</c>) or a tag without quotes never matches.
    /// </summary>
    public static Func<int, bool>? IfMatch(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var values = request.Headers.IfMatch;
        if (values.Count == 0)
        {
            return null;
        }
        var tags = values.SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.Ordinal);
        return tags.Contains("*") ? _ => true : version => tags.Contains(Tag(version));
    }

    /// <summary>A successful answer about one versioned resource (a handover or a follow-up) carries its version as the ETag.</summary>
    private static void SetVersionTag(HttpContext http, int status, string json)
    {
        if (status is < 200 or > 299)
        {
            return;
        }
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("version", out var version)
            && version.TryGetInt32(out var number))
        {
            http.Response.Headers.ETag = Tag(number);
        }
    }

    /// <summary>The handover form of an API request, or the error answer.</summary>
    private static async Task<(HandoverForm? Form, (int, object, string?)? Error)> FormAsync(IDbContextFactory<HandoverDbContext> dbFactory,
        ApiCaller caller, ApiHandoverInput input, CancellationToken ct)
    {
        (HandoverForm?, (int, object, string?)?) Bad(string detail) =>
            (null, Problem(caller, StatusCodes.Status400BadRequest, "validation", "error.api_validation", detail));

        if (input.Team is not { } teamUid)
        {
            return Bad("team is required.");
        }
        if (input.ShiftStart is not { } shiftStart || input.ShiftEnd is not { } shiftEnd)
        {
            return Bad("shiftStart and shiftEnd are required, as RFC 3339 times.");
        }
        if (ApiNames.ParsePriority(input.Priority) is not { } priority)
        {
            return Bad("priority must be normal, high or urgent.");
        }
        if (input.Source is { } source && !ValidSource(source))
        {
            return Bad("source.app must be an app id (such as business-checklists), source.title at most 100 characters and source.url an http or https address.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var team = await db.Teams.AsNoTracking().Include(t => t.WorkAreas).SingleOrDefaultAsync(t => t.Uid == teamUid, ct);
        if (team is null)
        {
            return (null, Problem(caller, StatusCodes.Status400BadRequest, "team", "error.team"));
        }
        int? workAreaId = null;
        if (input.WorkArea is { } areaUid)
        {
            workAreaId = team.WorkAreas.SingleOrDefault(a => a.Uid == areaUid)?.Id;
            if (workAreaId is null)
            {
                return (null, Problem(caller, StatusCodes.Status400BadRequest, "work_area", "error.work_area"));
            }
        }
        int? templateId = null;
        if (input.Template is { } templateUid)
        {
            templateId = await db.Templates.Where(t => t.Uid == templateUid && (t.TeamId == null || t.TeamId == team.Id)).Select(t => (int?)t.Id)
                .SingleOrDefaultAsync(ct);
            if (templateId is null)
            {
                return Bad("template is not a template of the team.");
            }
        }

        var form = new HandoverForm
        {
            TeamId = team.Id,
            WorkAreaId = workAreaId,
            TemplateId = templateId,
            Title = input.Title ?? "",
            ShiftLabel = input.ShiftLabel,
            ShiftStartUtc = shiftStart.UtcDateTime,
            ShiftEndUtc = shiftEnd.UtcDateTime,
            Priority = priority,
            Summary = input.Summary,
            SourceApp = input.Source?.App,
            SourceUrl = input.Source?.Url,
            SourceTitle = input.Source?.Title,
        };
        foreach (var (section, i) in (input.Sections ?? []).Select((s, i) => (s, i)))
        {
            if (ApiNames.ParseKind(section.Kind) is not { } kind)
            {
                return Bad($"sections[{i}].kind must be notes or checklist.");
            }
            form.Sections.Add(new SectionForm
            {
                Title = section.Title ?? "",
                Kind = kind,
                Text = kind == SectionKind.Notes ? section.Text : null,
                Items = kind == SectionKind.Checklist ? [.. (section.Items ?? []).Select(x => new ChecklistItemForm { Label = x.Label ?? "", Checked = x.Checked })] : [],
            });
        }
        form.Activities = [.. (input.Activities ?? []).Select(a => new ActivityForm { Text = a.Text ?? "", IsDone = a.Done, Note = a.Note })];
        foreach (var (followUp, i) in (input.FollowUps ?? []).Select((f, i) => (f, i)))
        {
            if (ApiNames.ParsePriority(followUp.Priority) is not { } followUpPriority)
            {
                return Bad($"followUps[{i}].priority must be normal, high or urgent.");
            }
            form.FollowUps.Add(new FollowUpForm { Title = followUp.Title ?? "", Detail = followUp.Detail, DueDate = followUp.DueDate, Priority = followUpPriority });
        }
        return (form, null);
    }

    private static bool ValidSource(ApiSource source) =>
        (source.App is null || (source.App.Length <= 40 && System.Text.RegularExpressions.Regex.IsMatch(source.App, "^[a-z][a-z0-9]*(-[a-z0-9]+)*$")))
        && (source.Title is null || source.Title.Length <= 100)
        && (source.Url is null || (source.Url.Length <= 500 && Uri.TryCreate(source.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)));

    private static async Task<Handover?> LoadAsync(HandoverService handovers, IDbContextFactory<HandoverDbContext> dbFactory, Actor actor, Guid uid,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var id = await db.Handovers.Where(h => h.Uid == uid).Select(h => (int?)h.Id).SingleOrDefaultAsync(ct);
        return id is null ? null : (await handovers.GetAsync(actor, id.Value, ct))?.Handover;
    }

    private static ApiHandover Detail(Handover h, string publicUrl) => new(
        h.Uid,
        Representations.Team(h.Team),
        Representations.WorkArea(h.WorkArea),
        h.Title,
        h.ShiftLabel,
        h.ShiftStartUtc,
        h.ShiftEndUtc,
        Representations.Name(h.Priority),
        Representations.Name(h.Status),
        h.Summary,
        h.CreatedUtc,
        h.SubmittedUtc,
        h.AcknowledgedUtc,
        h.Version,
        h.SourceApp is null && h.SourceUrl is null && h.SourceName is null ? null : new ApiSource(h.SourceApp, h.SourceName, h.SourceUrl),
        [.. h.Sections.OrderBy(s => s.SortOrder).Select(s => new ApiSection(s.Title, ApiNames.Kind(s.Kind), s.Required, s.Text,
            [.. Checklist.Parse(s.Checklist).Select(i => new ApiChecklistItem(i.Label, i.Checked))]))],
        [.. h.Activities.OrderBy(a => a.SortOrder).Select(a => new ApiActivity(a.Text, a.IsDone, a.Note))],
        [.. h.FollowUps.OrderBy(f => f.SortOrder).Select(f => Representations.FollowUp(f, h))],
        [.. h.Amendments.OrderBy(a => a.CreatedUtc).ThenBy(a => a.Id).Select(a => new ApiAmendment(a.Uid, a.CreatedUtc, a.Reason, a.Text,
            a.AcknowledgedUtc is not null, a.AcknowledgedUtc))],
        Representations.Link(publicUrl, h));

    /// <summary>The status and error of a refusal of the handover rules.</summary>
    private static (int, object, string?) Refused(ApiCaller caller, HandoverException e)
    {
        var status = e.Key switch
        {
            "not_found" => StatusCodes.Status404NotFound,
            "forbidden" or "acknowledge_person" or "acknowledge_own" => StatusCodes.Status403Forbidden,
            "conflict" or "locked" or "already_acknowledged" or "followup_closed" or "not_submitted" => StatusCodes.Status409Conflict,
            "version_mismatch" => StatusCodes.Status412PreconditionFailed,
            _ => StatusCodes.Status400BadRequest,
        };
        var message = e.Detail is null ? Text.Get(caller.Language, "error." + e.Key) : Text.Format(caller.Language, "error." + e.Key, e.Detail);
        return (status, new ApiError(e.Key, message), null);
    }

    private static (int, object, string?) Problem(ApiCaller caller, int status, string code, string messageKey, string? detail = null) =>
        (status, new ApiError(code, Text.Get(caller.Language, messageKey), detail), null);

    private static IResult Error(ApiCaller caller, int status, string code, string messageKey) =>
        Results.Json(new ApiError(code, Text.Get(caller.Language, messageKey)), Representations.Json, statusCode: status);

    private static IResult Invalid(ApiCaller caller, string detail) =>
        Results.Json(new ApiError("validation", Text.Get(caller.Language, "error.api_validation"), detail), Representations.Json,
            statusCode: StatusCodes.Status400BadRequest);

    private static IResult Ok<T>(T body) => Results.Json(body, Representations.Json);

    private static bool TryDate(string? value, out DateOnly? day)
    {
        day = null;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            day = parsed;
            return true;
        }
        return false;
    }

    private static bool TryLimit(int? limit, out int take)
    {
        take = limit ?? 50;
        return take is >= 1 and <= 100;
    }

    private static void DisableStatusPages(HttpContext http)
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }
    }

    /// <summary>An opaque cursor: the sort position of the last item of a page.</summary>
    private static class Cursor
    {
        public static string Write(DateTime at, int id) =>
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{at.Ticks.ToString(CultureInfo.InvariantCulture)}.{id.ToString(CultureInfo.InvariantCulture)}"))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static bool TryRead(string? cursor, out (DateTime At, int Id)? position)
        {
            position = null;
            if (string.IsNullOrEmpty(cursor))
            {
                return true;
            }
            try
            {
                var base64 = cursor.Replace('-', '+').Replace('_', '/');
                base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
                var parts = Encoding.ASCII.GetString(Convert.FromBase64String(base64)).Split('.');
                if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    && ticks >= 0 && ticks <= DateTime.MaxValue.Ticks && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    position = (new DateTime(ticks, DateTimeKind.Utc), id);
                    return true;
                }
            }
            catch (FormatException)
            {
            }
            return false;
        }
    }
}
