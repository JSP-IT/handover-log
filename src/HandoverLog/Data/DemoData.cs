using System.Globalization;
using System.Text;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Data;

/// <summary>
/// The example data that JSP-IT Business Suite adds and removes with one button: the teams, work areas and templates of
/// a small Finnish company, fictitious colleagues and a week of their handovers around today, with a handover and a
/// follow-up for the person who pressed the button (see <see cref="ExampleData"/>). Every row it adds is marked
/// <c>IsDemo</c>, and <see cref="RemoveAsync"/> removes exactly those rows. Existing records are never changed when the
/// data is added, and the data never sends email or webhook events.
/// </summary>
public static class DemoData
{
    /// <summary>The email domain of the demo users: the .invalid top-level domain is never a real, verified address.</summary>
    public const string EmailDomain = "demo.invalid";

    /// <summary>Adds one fresh set of demo data in one transaction, after removing an earlier set. Returns the number of demo rows now stored.</summary>
    public static async Task<int> ReplaceAsync(IDbContextFactory<HandoverDbContext> dbFactory, int callerId, ZoneClock clock, string language,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await RemoveAsync(db, ct);
        await AddAsync(db, callerId, clock, language, ct);
        var items = await CountAsync(db, ct);
        await tx.CommitAsync(ct);
        return items;
    }

    /// <summary>Removes the demo data in one transaction. Returns the number of demo rows left.</summary>
    public static async Task<int> ClearAsync(IDbContextFactory<HandoverDbContext> dbFactory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await RemoveAsync(db, ct);
        var items = await CountAsync(db, ct);
        await tx.CommitAsync(ct);
        return items;
    }

    /// <summary>The number of demo rows stored now.</summary>
    public static async Task<int> CountAsync(HandoverDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Users.CountAsync(u => u.IsDemo, ct)
            + await db.Teams.CountAsync(t => t.IsDemo, ct)
            + await db.WorkAreas.CountAsync(a => a.IsDemo, ct)
            + await db.Templates.CountAsync(t => t.IsDemo, ct)
            + await db.Handovers.CountAsync(h => h.IsDemo, ct)
            + await db.AuditEntries.CountAsync(e => e.IsDemo, ct);
    }

    /// <summary>
    /// Removes every demo row and nothing else, with what belongs to it (the sections, activities, follow-ups and
    /// amendments of a demo handover). Real records keep what they cannot be without: a demo team that has real
    /// handovers stays with its work areas, and so does a demo person who appears in real handovers, amendments or
    /// follow-ups; they become ordinary records. A real handover written from a demo template loses only the reference
    /// to the template, as when a template is deleted. Runs in the caller's transaction; the suite import uses it too.
    /// </summary>
    internal static async Task RemoveAsync(HandoverDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Teams.Where(t => t.IsDemo && db.Handovers.Any(h => h.TeamId == t.Id && !h.IsDemo))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, false), ct);
        await db.WorkAreas.Where(a => a.IsDemo && db.Teams.Any(t => t.Id == a.TeamId && !t.IsDemo))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDemo, false), ct);
        await db.Users.Where(u => u.IsDemo
                && (db.Handovers.Any(h => !h.IsDemo && (h.AuthorId == u.Id || h.RecipientId == u.Id || h.AcknowledgedById == u.Id))
                    || db.Amendments.Any(a => !a.Handover.IsDemo && (a.AuthorId == u.Id || a.AcknowledgedById == u.Id))
                    || db.FollowUps.Any(f => !f.Handover.IsDemo && (f.AssigneeId == u.Id || f.CompletedById == u.Id))))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDemo, false), ct);

        await db.Handovers.Where(h => h.IsDemo).ExecuteDeleteAsync(ct);
        await db.AuditEntries.Where(e => e.IsDemo).ExecuteDeleteAsync(ct);
        await db.Templates.Where(t => t.IsDemo).ExecuteDeleteAsync(ct);
        await db.WorkAreas.Where(a => a.IsDemo).ExecuteDeleteAsync(ct);
        await db.Teams.Where(t => t.IsDemo).ExecuteDeleteAsync(ct);
        await db.Users.Where(u => u.IsDemo).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Adds one set of demo data, with the days relative to today in the clock's time zone and the texts in the
    /// language. The person behind <paramref name="callerId"/> joins the demo teams, receives the latest reception
    /// handover to acknowledge and gets a follow-up of it.
    /// </summary>
    private static async Task AddAsync(HandoverDbContext db, int callerId, ZoneClock clock, string language, CancellationToken ct)
    {
        var fi = Localization.Text.Normalize(language) == "fi";
        var caller = await db.Users.SingleAsync(u => u.Id == callerId, ct);
        var now = clock.UtcNow;

        // Fictitious colleagues who cannot sign in: no password, no single sign-on account, inactive, no email.
        var emails = (await db.Users.Select(u => u.Email).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        User Person(ExamplePerson p)
        {
            var name = fi ? p.FinnishName : p.EnglishName;
            var local = Ascii(name.Replace(' ', '.'));
            var email = $"{local}@{EmailDomain}";
            for (var n = 2; !emails.Add(email); n++)
            {
                email = $"{local}{n.ToString(CultureInfo.InvariantCulture)}@{EmailDomain}";
            }
            var user = new User
            {
                Name = name,
                Email = email,
                Role = p.Role,
                Locale = fi ? "fi" : "en",
                IsActive = false,
                EmailNotifications = false,
                CreatedUtc = now.AddDays(-60),
                IsDemo = true,
            };
            db.Users.Add(user);
            return user;
        }

        await ExampleData.AddAsync(db, clock, language, isDemo: true, Person, caller, ct);
    }

    /// <summary>"eeva.esimerkki" from "Eeva.Esimerkki", without the dots of ä and ö.</summary>
    private static string Ascii(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.ToLowerInvariant(c));
            }
        }
        return plain.ToString();
    }
}
