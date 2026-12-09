using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HandoverLog.Data;

/// <summary>Chooses SQLite or PostgreSQL from the configuration and registers the matching context.</summary>
public static class DatabaseProvider
{
    public static void AddHandoverDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = (configuration["Database:Provider"] ?? "sqlite").Trim().ToLowerInvariant();
        var connectionString = configuration.GetConnectionString("Default");

        switch (provider)
        {
            case "sqlite":
                connectionString ??= "Data Source=handover-log.db";
                services.AddDbContextFactory<SqliteHandoverDbContext>(o => o.UseSqlite(connectionString));
                services.AddSingleton<IDbContextFactory<HandoverDbContext>, Adapter<SqliteHandoverDbContext>>();
                break;
            case "postgres" or "postgresql" or "pgsql":
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException("ConnectionStrings__Default is required for PostgreSQL.");
                }
                services.AddDbContextFactory<PostgresHandoverDbContext>(o => o.UseNpgsql(connectionString));
                services.AddSingleton<IDbContextFactory<HandoverDbContext>, Adapter<PostgresHandoverDbContext>>();
                break;
            default:
                throw new InvalidOperationException($"Unknown Database:Provider '{provider}'. Use sqlite or postgres.");
        }
    }

    private sealed class Adapter<T>(IDbContextFactory<T> inner) : IDbContextFactory<HandoverDbContext>
        where T : HandoverDbContext
    {
        public HandoverDbContext CreateDbContext() => inner.CreateDbContext();
    }
}

/// <summary>Used by "dotnet ef migrations add ... --context SqliteHandoverDbContext".</summary>
public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteHandoverDbContext>
{
    public SqliteHandoverDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteHandoverDbContext>().UseSqlite("Data Source=design.db").Options);
}

/// <summary>Used by "dotnet ef migrations add ... --context PostgresHandoverDbContext".</summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresHandoverDbContext>
{
    public PostgresHandoverDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresHandoverDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
