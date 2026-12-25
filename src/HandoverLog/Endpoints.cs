using System.Security.Claims;
using System.Text.Json;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Localization;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog;

/// <summary>HTTP endpoints outside the Blazor pages: sign-out, language and personal data exports.</summary>
public static class Endpoints
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Map(WebApplication app)
    {
        app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery, SuiteSettings suite, SuiteTokenStore tokens) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            // The session's tokens for calls to other apps are discarded with it.
            tokens.Remove(context.User);
            // A session from single sign-on also ends at the provider, which then sends the browser back here.
            var idToken = await SingleSignOn.SessionIdTokenAsync(context);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            // The sign-in page shows a notice for it, also when the provider sends the browser to the start page.
            SingleSignOn.RememberSignOut(context);
            var endSession = await SingleSignOn.EndSessionUrlAsync(context, suite, idToken);
            return endSession is null ? Results.LocalRedirect("/login") : Results.Redirect(endSession);
        });

        app.MapPost("/language", async (HttpContext context, IAntiforgery antiforgery, IDbContextFactory<HandoverDbContext> dbFactory) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }
            var form = await context.Request.ReadFormAsync();
            var language = Text.Normalize(form["language"]);
            var returnUrl = form["returnUrl"].ToString();
            context.Response.Cookies.Append(LanguageProvider.CookieName, language, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromDays(365),
            });

            if (context.User.Identity?.IsAuthenticated == true)
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                var user = await db.Users.FindAsync(context.User.Id());
                if (user is not null)
                {
                    user.Locale = language;
                    await db.SaveChangesAsync();
                    // The new cookie keeps the session's ID token (for signing out at the provider) and its tokens for
                    // calls to other apps.
                    var principal = AccountService.Principal(user);
                    if (context.User.FindFirst(SuiteTokenStore.SessionClaim) is { } session)
                    {
                        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(session.Type, session.Value));
                    }
                    var current = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, current.Properties);
                }
            }
            return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
        });

        app.MapGet("/account/data.json", async (HttpContext context, IDbContextFactory<HandoverDbContext> dbFactory) =>
            await PersonalDataAsync(dbFactory, context.User.Id(), "my-data.json")).RequireAuthorization();

        app.MapGet("/admin/users/{id:int}/data.json", async (int id, IDbContextFactory<HandoverDbContext> dbFactory) =>
            await PersonalDataAsync(dbFactory, id, $"user-{id}-data.json"))
            .RequireAuthorization(policy => policy.RequireRole(nameof(UserRole.Admin)));
    }

    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        // Browsers leave tabs and line breaks out of an address, so "/\t/host" would mean "//host".
        && !url.Any(char.IsControl);

    private static async Task<IResult> PersonalDataAsync(IDbContextFactory<HandoverDbContext> dbFactory, int userId, string fileName)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var data = await PersonalData.ForUserAsync(db, userId);
        return data is null
            ? Results.NotFound()
            : Results.File(JsonSerializer.SerializeToUtf8Bytes(data, Json), "application/json", fileName);
    }
}

/// <summary>
/// Everything the application stores about a person, for access requests: the account, team memberships, the
/// handovers they wrote or received, their amendments and follow-ups, the equipment problems they reported, the
/// follow-ups they sent as tasks to other apps, and the audit entries of their actions.
/// </summary>
public static class PersonalData
{
    public static async Task<object?> ForUserAsync(HandoverDbContext db, int userId)
    {
        ArgumentNullException.ThrowIfNull(db);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
        if (user is null)
        {
            return null;
        }
        var teams = await db.TeamMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.Team.Name).OrderBy(n => n).ToListAsync();
        var handovers = await db.Handovers.AsNoTracking().Include(h => h.Team)
            .Where(h => h.AuthorId == userId || h.RecipientId == userId || h.AcknowledgedById == userId)
            .OrderBy(h => h.ShiftStartUtc).ToListAsync();
        var amendments = await db.Amendments.AsNoTracking()
            .Where(a => a.AuthorId == userId || a.AcknowledgedById == userId).OrderBy(a => a.CreatedUtc).ToListAsync();
        var followUps = await db.FollowUps.AsNoTracking()
            .Where(f => f.AssigneeId == userId || f.CompletedById == userId).OrderBy(f => f.CreatedUtc).ToListAsync();
        var equipmentProblems = await db.EquipmentProblems.AsNoTracking().Where(p => p.ReportedById == userId).OrderBy(p => p.CreatedUtc).ToListAsync();
        var sentTasks = await db.FollowUpTasks.AsNoTracking().Include(t => t.FollowUp).Where(t => t.SentById == userId).OrderBy(t => t.SentUtc).ToListAsync();
        var audit = await db.AuditEntries.AsNoTracking().Where(e => e.ActorId == userId).OrderBy(e => e.Utc).ToListAsync();
        return new
        {
            exportedUtc = DateTime.UtcNow,
            account = new
            {
                user.Name,
                user.Email,
                role = user.Role.ToString(),
                language = user.Locale,
                active = user.IsActive,
                emailNotifications = user.EmailNotifications,
                singleSignOn = user.OidcSubject is not null,
                createdUtc = user.CreatedUtc,
                lastLoginUtc = user.LastLoginUtc,
            },
            teams,
            handovers = handovers.Select(h => new
            {
                id = h.Uid,
                team = h.Team.Name,
                h.Title,
                h.ShiftStartUtc,
                h.ShiftEndUtc,
                status = h.Status.ToString(),
                author = h.AuthorId == userId,
                recipient = h.RecipientId == userId,
                acknowledgedByYou = h.AcknowledgedById == userId,
                h.AcknowledgedUtc,
                acknowledgementNote = h.AcknowledgedById == userId ? h.AcknowledgementNote : null,
            }),
            amendments = amendments.Select(a => new
            {
                id = a.Uid,
                author = a.AuthorId == userId,
                a.CreatedUtc,
                reason = a.AuthorId == userId ? a.Reason : null,
                acknowledgedByYou = a.AcknowledgedById == userId,
                a.AcknowledgedUtc,
            }),
            followUps = followUps.Select(f => new
            {
                id = f.Uid,
                f.Title,
                assignedToYou = f.AssigneeId == userId,
                completedByYou = f.CompletedById == userId,
                status = f.Status.ToString(),
                f.DueDate,
                f.CompletedUtc,
            }),
            equipmentProblems = equipmentProblems.Select(p => new
            {
                id = p.Uid,
                kind = p.Kind.ToString(),
                item = $"{p.ItemTag} {p.ItemName}",
                p.Note,
                p.CreatedUtc,
                p.LinkedUtc,
                p.ProblemUrl,
            }),
            followUpsSentAsTasks = sentTasks.Select(t => new
            {
                followUp = t.FollowUp.Uid,
                app = t.AppName,
                t.Title,
                t.TaskUrl,
                t.SentUtc,
            }),
            audit = audit.Select(e => new { e.Utc, e.Action, e.Target }),
        };
    }
}
