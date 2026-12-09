using HandoverLog.Auth;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog.Data;

/// <summary>
/// Fictional sample data for trying the application (Seed:SampleData): an administrator, a supervisor and six
/// employees in three teams, two templates and a week of handovers around today. Everyone has the password
/// "demo-password" and an address at example.com (admin@example.com, supervisor@example.com,
/// employee@example.com, ...). Never use it in production.
/// </summary>
public static class SampleData
{
    public const string Password = "demo-password";

    public static async Task SeedAsync(HandoverDbContext db, TimeProvider time, string language)
    {
        ArgumentNullException.ThrowIfNull(db);
        var fi = Localization.Text.Normalize(language) == "fi";
        var settings = await db.Settings.SingleAsync();
        settings.OrganizationName = fi ? "Esimerkki Oy" : "Example Ltd";
        var clock = new ZoneClock(ZoneClock.FindZone(settings.TimeZoneId), time);
        var now = clock.UtcNow;

        User Person(string key, string name, UserRole role)
        {
            var user = new User
            {
                Name = name,
                Email = $"{key}@example.com",
                Role = role,
                Locale = fi ? "fi" : "en",
                CreatedUtc = now.AddDays(-30),
            };
            AccountService.SetPassword(user, Password);
            db.Users.Add(user);
            return user;
        }
        Person("admin", fi ? "Hanna Hallinto" : "Helen Admin", UserRole.Admin);
        await ExampleData.AddAsync(db, clock, language, isDemo: false,
            p => Person(p.Key, fi ? p.FinnishName : p.EnglishName, p.Role), caller: null, CancellationToken.None);
    }
}
