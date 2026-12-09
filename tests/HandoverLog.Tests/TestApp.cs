using System.Collections.Concurrent;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Handovers;
using HandoverLog.Integration;
using HandoverLog.Suite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HandoverLog.Tests;

public sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

public sealed class RecordingNotifier : IHandoverNotifier
{
    public ConcurrentQueue<HandoverEvent> Events { get; } = new();

    public void Enqueue(HandoverEvent handoverEvent) => Events.Enqueue(handoverEvent);
}

/// <summary>A webhook receiver in memory: records every request and answers with the next queued status (200 when none).</summary>
public sealed class FakeWebhookReceiver : HttpMessageHandler, IHttpClientFactory
{
    public sealed record Received(Uri Url, Dictionary<string, string> Headers, string ContentType, byte[] Body);

    public ConcurrentQueue<Received> Requests { get; } = new();

    public ConcurrentQueue<int> Answers { get; } = new();

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Requests.Enqueue(new Received(request.RequestUri!, headers, request.Content?.Headers.ContentType?.ToString() ?? "", body));
        var status = Answers.TryDequeue(out var next) ? next : 200;
        if (status == 0)
        {
            throw new HttpRequestException("Connection refused (test).");
        }
        return new HttpResponseMessage((System.Net.HttpStatusCode)status);
    }
}

/// <summary>
/// The application's services on a fresh database of their own. SQLite by default; with HL_TEST_PROVIDER=postgres
/// and HL_TEST_POSTGRES set to a connection string, each test gets a new PostgreSQL database instead.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    /// <summary>Monday 22 March 2027, 08:00 in Helsinki (UTC+2). The clocks go forward on Sunday 28 March.</summary>
    public static readonly DateTimeOffset StartTime = new(2027, 3, 22, 6, 0, 0, TimeSpan.Zero);

    public static readonly DateOnly Monday = new(2027, 3, 22);

    private readonly ServiceProvider provider;
    private readonly string? sqlitePath;

    private TestApp(ServiceProvider provider, string? sqlitePath)
    {
        this.provider = provider;
        this.sqlitePath = sqlitePath;
    }

    public static bool UsesPostgres =>
        string.Equals(Environment.GetEnvironmentVariable("HL_TEST_PROVIDER"), "postgres", StringComparison.OrdinalIgnoreCase);

    public IServiceProvider Services => provider;

    public ManualTime Time => provider.GetRequiredService<ManualTime>();

    public RecordingNotifier Notifier => provider.GetRequiredService<RecordingNotifier>();

    public HandoverService Handovers => provider.GetRequiredService<HandoverService>();

    public AdminService Admin => provider.GetRequiredService<AdminService>();

    public AccountService Accounts => provider.GetRequiredService<AccountService>();

    public SettingsService Settings => provider.GetRequiredService<SettingsService>();

    public IDbContextFactory<HandoverDbContext> Db => provider.GetRequiredService<IDbContextFactory<HandoverDbContext>>();

    public IntegrationService Integrations => provider.GetRequiredService<IntegrationService>();

    public WebhookDispatcher Dispatcher => provider.GetRequiredService<WebhookDispatcher>();

    public FakeWebhookReceiver Receiver => provider.GetRequiredService<FakeWebhookReceiver>();

    /// <summary>The connection settings of a fresh database, for a test server of the whole application.</summary>
    public static Dictionary<string, string?> NewDatabase(out string? sqlitePath)
    {
        sqlitePath = null;
        var values = new Dictionary<string, string?>();
        if (UsesPostgres)
        {
            var server = Environment.GetEnvironmentVariable("HL_TEST_POSTGRES")
                ?? throw new InvalidOperationException("Set HL_TEST_POSTGRES to a PostgreSQL connection string.");
            values["Database:Provider"] = "postgres";
            var builder = new NpgsqlConnectionStringBuilder(server) { Database = $"hl_test_{Guid.NewGuid():N}" };
            // The test classes create their databases at the same time, which can keep a busy server from answering a
            // new connection within the default 15 seconds.
            builder.Timeout = Math.Max(builder.Timeout, 60);
            values["ConnectionStrings:Default"] = builder.ConnectionString;
        }
        else
        {
            sqlitePath = Path.Combine(Path.GetTempPath(), $"hl-test-{Guid.NewGuid():N}.db");
            values["Database:Provider"] = "sqlite";
            values["ConnectionStrings:Default"] = $"Data Source={sqlitePath};Pooling=False";
        }
        return values;
    }

    public static async Task<TestApp> CreateAsync(Dictionary<string, string?>? settings = null)
    {
        var values = NewDatabase(out var path);
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddHandoverDatabase(config);
        services.AddSingleton(new ManualTime(StartTime));
        services.AddSingleton<TimeProvider>(sp => sp.GetRequiredService<ManualTime>());
        services.AddSingleton<RecordingNotifier>();
        services.AddSingleton<IHandoverNotifier>(sp => sp.GetRequiredService<RecordingNotifier>());
        services.AddSingleton(SuiteSettings.Load(config));
        services.AddSingleton<IEventOutbox, WebhookOutbox>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<HandoverChanges>();
        services.AddSingleton<HandoverService>();
        services.AddSingleton<AdminService>();
        services.AddSingleton<AccountService>();
        services.AddSingleton<RetentionService>();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton(new OutboundGuard(allowPrivateNetworks: false));
        services.AddSingleton<IntegrationService>();
        services.AddSingleton<IdempotencyStore>();
        services.AddSingleton<FakeWebhookReceiver>();
        services.AddSingleton<IHttpClientFactory>(sp => sp.GetRequiredService<FakeWebhookReceiver>());
        services.AddSingleton<WebhookDispatcher>();

        var app = new TestApp(services.BuildServiceProvider(), path);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            var row = await db.Settings.SingleAsync();
            row.InstallationId = "test-installation";
            await db.SaveChangesAsync();
        }
        app.Settings.Reload();
        return app;
    }

    public async Task<User> UserAsync(string name, UserRole role = UserRole.Employee, params Team[] teams)
    {
        var user = new User { Name = name, Email = $"{name.ToLowerInvariant()}@example.com", Role = role, Locale = "en" };
        AccountService.SetPassword(user, "correct-horse-battery");
        await using var db = await Db.CreateDbContextAsync();
        db.Users.Add(user);
        foreach (var team in teams)
        {
            db.TeamMembers.Add(new TeamMember { TeamId = team.Id, User = user });
        }
        await db.SaveChangesAsync();
        return user;
    }

    public async Task<Team> TeamAsync(string name, string? timeZoneId = null, params string[] workAreas)
    {
        var team = new Team { Name = name, TimeZoneId = timeZoneId, WorkAreas = [.. workAreas.Select(a => new WorkArea { Name = a })] };
        await using var db = await Db.CreateDbContextAsync();
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    public async Task JoinAsync(User user, Team team)
    {
        await using var db = await Db.CreateDbContextAsync();
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = user.Id });
        await db.SaveChangesAsync();
    }

    public static Actor As(User user) => Actor.For(user);

    /// <summary>A handover of the shift that ended now: 8 hours, with a notes section, an activity and a follow-up.</summary>
    public HandoverForm Form(Team team, string title = "Night shift", int? assigneeId = null) => new()
    {
        TeamId = team.Id,
        Title = title,
        ShiftStartUtc = Time.GetUtcNow().UtcDateTime.AddHours(-8),
        ShiftEndUtc = Time.GetUtcNow().UtcDateTime,
        Summary = "Quiet night. The cold room door needs checking.",
        Sections = [new SectionForm { Title = "Situation", Kind = SectionKind.Notes, Required = true, Text = "All in order." }],
        Activities = [new ActivityForm { Text = "Temperatures logged", IsDone = true }],
        FollowUps = [new FollowUpForm { Title = "Check the door seal", AssigneeId = assigneeId, Priority = Priority.High }],
    };

    public async Task<Handover> SubmittedAsync(User author, Team team, string title = "Night shift", int? assigneeId = null) =>
        await Handovers.CreateAsync(As(author), Form(team, title, assigneeId), submit: true);

    public async Task<Handover> LoadAsync(int id)
    {
        await using var db = await Db.CreateDbContextAsync();
        return await db.Handovers.AsNoTracking().Include(h => h.Sections).Include(h => h.Activities).Include(h => h.FollowUps)
            .Include(h => h.Amendments).AsSplitQuery().SingleAsync(h => h.Id == id);
    }

    public async ValueTask DisposeAsync()
    {
        await using (var db = await Db.CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }
        await provider.DisposeAsync();
        if (sqlitePath is not null)
        {
            foreach (var file in new[] { sqlitePath, sqlitePath + "-wal", sqlitePath + "-shm" })
            {
                File.Delete(file);
            }
        }
    }
}
