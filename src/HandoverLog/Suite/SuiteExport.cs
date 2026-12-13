using System.Text.Json;
using System.Text.Json.Serialization;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Handovers;
using HandoverLog.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Suite;

/// <summary>A format of export document that the import reads.</summary>
public sealed record ImportFormat(string Format, IReadOnlyList<int> FormatVersions);

/// <summary>The answer of <c>GET /api/suite/import</c>: whether the app can take an import.</summary>
public sealed record ImportStatus(int Contract, string App, bool Empty, IReadOnlyDictionary<string, int> Blocking, bool Demo,
    IReadOnlyList<ImportFormat> Accepts, string? ImportedFrom);

/// <summary>How many people of the document were matched to existing users and how many were created.</summary>
public sealed record ImportedUsers(int Matched, int Created);

/// <summary>The answer of a successful <c>POST /api/suite/import</c>.</summary>
public sealed record ImportResponse(int Contract, string App, IReadOnlyDictionary<string, int> Imported, ImportedUsers Users);

/// <summary>
/// A refused import: <c>unsupported_format</c> or <c>invalid_document</c> (with a detail in English), as the suite
/// contract describes, and the translated <c>message</c> of the interoperability standard.
/// </summary>
public sealed record ImportError(string Error, string Message, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null);

/// <summary>An import refused because the app already has data of its own.</summary>
public sealed record ImportNotEmpty(string Error, string Message, IReadOnlyDictionary<string, int> Blocking);

/// <summary>
/// Moving to another JSP-IT Business Suite installation (integration contract 1): <c>GET /api/suite/export</c> gives the
/// whole export document, <c>GET /api/suite/import</c> tells whether the app is empty and <c>POST /api/suite/import</c>
/// imports a document into an empty app. Administrators only; the checks are those of the other suite endpoints. See
/// <see cref="SuiteExportData"/>.
/// </summary>
public static class SuiteExport
{
    public const string ExportPath = "/api/suite/export";
    public const string ImportPath = "/api/suite/import";

    /// <summary>The largest import request: an export document of at least 60 MB fits.</summary>
    public const long MaxImportBytes = 64L * 1024 * 1024;

    private const string Refusal = "Only administrators can export or import the data.";

    private static readonly Func<string, string> RefusalMessage = language => Text.Get(language, "error.suite_export_admin");

    public static void MapSuiteExport(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExportPath, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            TimeProvider time, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await SuiteDemo.AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, RefusalMessage, ct);
            if (user is null)
            {
                return error;
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var document = await SuiteExportData.ExportAsync(db, time.GetUtcNow(), ct);
            return Results.Json(document, SuiteExportData.Json, "application/json");
        }).AllowAnonymous();

        app.MapGet(ImportPath, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await SuiteDemo.AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, RefusalMessage, ct);
            if (user is null)
            {
                return error;
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var blocking = await SuiteExportData.BlockingAsync(db, ct);
            var importedFrom = await db.Settings.AsNoTracking().Select(s => s.LastImportId).FirstOrDefaultAsync(ct);
            return Results.Json(new ImportStatus(1, SuiteSummary.App, blocking.Count == 0, blocking, await DemoData.CountAsync(db, ct) > 0,
                [new ImportFormat(SuiteExportData.Format, [SuiteExportData.FormatVersion])], importedFrom));
        }).AllowAnonymous();

        app.MapPost(ImportPath, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<HandoverDbContext> dbFactory,
            SettingsService settings, HandoverChanges changes, IConfiguration configuration, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteDemo.AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, RefusalMessage, ct);
            if (user is null)
            {
                return error;
            }

            JsonDocument body;
            try
            {
                body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            }
            catch (JsonException)
            {
                return Invalid(language, "The body is not a JSON document.");
            }
            catch (BadHttpRequestException e)
            {
                return e.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? SuiteErrors.Problem(e.StatusCode, "too_large", Text.Get(language, "error.suite_too_large"), "The request body cannot be read.")
                    : SuiteErrors.Problem(e.StatusCode, "invalid_json", Text.Get(language, "error.api_json"), "The request body cannot be read.");
            }

            using (body)
            {
                var (request, refused) = Read(body.RootElement, language);
                if (request is null)
                {
                    return refused;
                }

                ImportOutcome outcome;
                try
                {
                    outcome = await SuiteExportData.ImportAsync(dbFactory, request.Value.Plan, request.Value.ExportId, settings.Clock.UtcNow, ct);
                }
                catch (DbUpdateException)
                {
                    return Invalid(language, "The database refused a record of the document.");
                }
                if (!outcome.Succeeded)
                {
                    return Results.Json(new ImportNotEmpty("not_empty", Text.Get(language, "error.suite_not_empty"), outcome.Blocking),
                        statusCode: StatusCodes.Status409Conflict);
                }

                // The new settings take effect at once, and open pages show the handovers.
                settings.Reload();
                changes.Publish(0);
                Log.DataImported(loggers.CreateLogger("SuiteExport"), request.Value.ExportId, outcome.UsersMatched, outcome.UsersCreated);
                return Results.Json(new ImportResponse(1, SuiteSummary.App, outcome.Imported, new ImportedUsers(outcome.UsersMatched, outcome.UsersCreated)));
            }
        }).AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes));
    }

    /// <summary>
    /// Reads and checks an import request: <c>contract</c>, <c>exportId</c>, the document's format and version, the
    /// URL rewrites and the document itself. Returns the validated plan, with the rewrites applied to the stored
    /// addresses of other apps (the <c>sourceUrl</c> of handovers from other apps, and the item and report addresses of
    /// equipment problems in Equipment Checkout), or the error answer, whose
    /// <c>message</c> is in <paramref name="language"/>.
    /// </summary>
    internal static ((ImportPlan Plan, string ExportId)? Request, IResult Error) Read(JsonElement root, string language)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, Invalid(language, "The body must be a JSON object."));
        }
        if (!root.TryGetProperty("contract", out var contract) || contract.ValueKind != JsonValueKind.Number || !contract.TryGetInt32(out var version)
            || version != 1)
        {
            return (null, Invalid(language, "contract must be 1."));
        }
        if (!root.TryGetProperty("exportId", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 100 } exportId)
        {
            return (null, Invalid(language, "exportId must be a string of 1 to 100 characters."));
        }
        if (!root.TryGetProperty("document", out var document) || document.ValueKind != JsonValueKind.Object)
        {
            return (null, Invalid(language, "document must be an export document."));
        }
        if (!document.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != SuiteExportData.Format
            || !document.TryGetProperty("formatVersion", out var formatVersion) || formatVersion.ValueKind != JsonValueKind.Number
            || !formatVersion.TryGetInt32(out var number) || number is < 1 or > SuiteExportData.FormatVersion)
        {
            return (null, Results.Json(new ImportError("unsupported_format", Text.Get(language, "error.suite_unsupported_format")),
                statusCode: StatusCodes.Status400BadRequest));
        }
        var rewrites = new List<(string From, string To)>();
        if (root.TryGetProperty("urlRewrites", out var rewriteList) && rewriteList.ValueKind != JsonValueKind.Null)
        {
            if (!ValidRewrites(rewriteList))
            {
                return (null, Invalid(language, "urlRewrites must be a list of {\"from\": url, \"to\": url} with http or https addresses."));
            }
            rewrites = [.. rewriteList.EnumerateArray().Select(r => (r.GetProperty("from").GetString()!, r.GetProperty("to").GetString()!))
                .OrderByDescending(r => r.Item1.Length)];
        }

        try
        {
            if (!document.TryGetProperty("users", out var usersElement) || !document.TryGetProperty("data", out var dataElement))
            {
                return (null, Invalid(language, "The document needs users and data."));
            }
            var users = usersElement.Deserialize<List<ExportUser>>(SuiteExportData.Json) ?? throw new InvalidDocumentException("users must be a list.");
            var data = dataElement.Deserialize<ExportData>(SuiteExportData.Json) ?? throw new InvalidDocumentException("data must be an object.");
            if (rewrites.Count > 0)
            {
                data = data with
                {
                    Handovers = [.. data.Handovers.Select(h => h with
                    {
                        SourceUrl = Rewrite(h.SourceUrl, rewrites),
                        FollowUps = [.. h.FollowUps.Select(f => f with
                        {
                            Tasks = f.Tasks?.Select(t => t with { TaskUrl = Rewrite(t.TaskUrl, rewrites) }).ToList(),
                        })],
                        EquipmentProblems = h.EquipmentProblems?.Select(p => p with
                        {
                            ItemUrl = Rewrite(p.ItemUrl, rewrites),
                            ProblemUrl = Rewrite(p.ProblemUrl, rewrites),
                        }).ToList(),
                    })],
                };
            }
            return ((SuiteExportData.Validate(users, data), exportId), Results.Empty);
        }
        catch (JsonException e)
        {
            return (null, Invalid(language, e.Message));
        }
        catch (InvalidDocumentException e)
        {
            return (null, Invalid(language, e.Message));
        }
    }

    /// <summary>The address with the longest matching <c>from</c> prefix replaced by its <c>to</c>.</summary>
    internal static string? Rewrite(string? url, IReadOnlyList<(string From, string To)> rewrites)
    {
        if (url is null)
        {
            return null;
        }
        foreach (var (from, to) in rewrites)
        {
            if (url.StartsWith(from, StringComparison.Ordinal))
            {
                return to + url[from.Length..];
            }
        }
        return url;
    }

    private static bool ValidRewrites(JsonElement rewrites) =>
        rewrites.ValueKind == JsonValueKind.Array && rewrites.EnumerateArray().All(r => r.ValueKind == JsonValueKind.Object
            && HttpUrl(r, "from") && HttpUrl(r, "to"));

    private static bool HttpUrl(JsonElement rewrite, string name) =>
        rewrite.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static IResult Invalid(string language, string detail) =>
        Results.Json(new ImportError("invalid_document", Text.Get(language, "error.suite_invalid_document"), detail),
            statusCode: StatusCodes.Status400BadRequest);
}
