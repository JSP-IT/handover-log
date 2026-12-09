using HandoverLog.Data;
using HandoverLog.Handovers;
using Microsoft.EntityFrameworkCore;

namespace HandoverLog;

public static class Startup
{
    /// <summary>
    /// Applies database migrations, gives the installation its id (the source of webhook events) and, when asked to,
    /// adds the sample data to an empty database.
    /// </summary>
    public static async Task PrepareDatabaseAsync(IServiceProvider services, IConfiguration config)
    {
        var factory = services.GetRequiredService<IDbContextFactory<HandoverDbContext>>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
        await using (var db = await factory.CreateDbContextAsync())
        {
            if (config.GetValue("Database:Migrate", true))
            {
                if (db.Database.IsSqlite())
                {
                    var file = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
                    var folder = Path.GetDirectoryName(Path.GetFullPath(file));
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }
                }
                await db.Database.MigrateAsync();
                if (db.Database.IsSqlite())
                {
                    // Write-ahead logging lets pages read while a handover is being saved.
                    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                }
            }

            var settings = await db.Settings.SingleAsync();
            if (settings.InstallationId.Length == 0)
            {
                settings.InstallationId = Guid.NewGuid().ToString();
                await db.SaveChangesAsync();
            }

            if (config.GetValue("Seed:SampleData", false) && !await db.Teams.AnyAsync())
            {
                var language = config["App:DefaultLanguage"] ?? "fi";
                await SampleData.SeedAsync(db, services.GetRequiredService<TimeProvider>(), language);
                Log.SampleDataAdded(logger);
            }
        }
        services.GetRequiredService<SettingsService>().Reload();
    }
}
