using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using HandoverLog.Auth;
using HandoverLog.Data;
using HandoverLog.Domain;
using HandoverLog.Email;
using HandoverLog.Handovers;
using HandoverLog.Integration;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace HandoverLog.Tests;

public sealed class IsolatedModeTests
{
    /// <summary>Every setting that would connect out, and single sign-on as the only way in.</summary>
    private static Dictionary<string, string> Everything(string value = "true", int mailPort = 25)
    {
        var settings = FakeOidcProvider.Settings(localLogin: false);
        settings["SUITE_INTERNAL_URL"] = "http://portal.example.test";
        settings["SUITE_EQUIPMENT_URL"] = "http://equipment.example.test";
        settings["SUITE_TASK_URLS"] = "http://tasks.example.test";
        settings["Webhooks:AllowPrivateNetworks"] = "true";
        settings["Email:Host"] = "127.0.0.1";
        settings["Email:Port"] = mailPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["Email:Password"] = "mail-password";
        settings["Email:From"] = "app@example.test";
        settings["ISOLATED_MODE"] = value;
        settings["Logging:LogLevel:Default"] = "Information";
        return settings;
    }

    private static SuiteSettings Load(Dictionary<string, string> settings) =>
        SuiteSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(settings!).Build());

    [Fact]
    public void Isolated_mode_wins_over_the_other_settings_and_false_changes_nothing()
    {
        var on = Load(Everything());
        Assert.Equal((true, false, true, false, false, ""), (on.Isolated, on.Enabled, on.LocalLogin, on.SuiteBarEnabled, on.KeepsTokens, on.SuiteUrl));
        Assert.Equal(
        [
            "AUTH_LOCAL_LOGIN", "Email__From", "Email__Host", "Email__Password", "OIDC_CLIENT_SECRET", "OIDC_ISSUER",
            "OIDC_PROVIDER_NAME", "SUITE_EQUIPMENT_URL", "SUITE_INTERNAL_URL", "SUITE_TASK_URLS", "SUITE_URL",
            "Webhooks__AllowPrivateNetworks",
        ], on.Ignored.Order(StringComparer.Ordinal));

        var off = Load(Everything("false"));
        Assert.Equal((false, true, false, true), (off.Isolated, off.Enabled, off.LocalLogin, off.SuiteBarEnabled));
        Assert.Empty(off.Ignored);
        Assert.False(Load([]).Isolated);
        Assert.Contains("ISOLATED_MODE must be true or false", Assert.Throws<InvalidOperationException>(() => Load(Everything("ture"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_app_works_alone_with_every_outbound_setting_given()
    {
        var log = new Lines();
        await using var app = new AppFactory { Settings = Everything(), TestServices = s => s.AddLogging(l => l.AddProvider(log)) };
        var anonymous = app.Client();
        var login = await anonymous.GetStringAsync("/login");
        Assert.Contains("type=\"password\"", login, StringComparison.Ordinal);
        Assert.DoesNotContain("auth/oidc/login", login, StringComparison.Ordinal);
        foreach (var path in new[] { "/auth/oidc/login", "/api/suite/summary", "/api/suite/feed", "/api/suite/agenda", "/api/suite/notifications", "/api/suite/demo", "/api/suite/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsync(BackchannelLogout.Path, null)).StatusCode);

        // The log has the names of the ignored settings, never their values.
        var ignored = Assert.Single(log.All, l => l.StartsWith("Isolated mode", StringComparison.Ordinal));
        Assert.Contains("OIDC_ISSUER", ignored, StringComparison.Ordinal);
        foreach (var secret in new[] { "example.test", "127.0.0.1", "mail-password", FakeOidcProvider.ClientSecret })
        {
            Assert.DoesNotContain(secret, ignored, StringComparison.Ordinal);
        }

        // Administrators see the badge on every page and the reason in the settings.
        var admin = await app.SignInAsync("admin@example.com");
        var settings = await admin.GetStringAsync("/admin/settings");
        Assert.Contains("isolated-badge\">Isolated<", settings, StringComparison.Ordinal);
        Assert.Contains("this app makes no outbound connections", settings, StringComparison.Ordinal);
        Assert.Contains("email and webhooks are off", settings, StringComparison.Ordinal);
        Assert.Contains("Off in isolated mode", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("suite.example.test", settings, StringComparison.Ordinal);
        Assert.Contains("isolated-badge", await admin.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.GetAsync(SuiteBarClient.Path)).StatusCode);
        Assert.DoesNotContain("isolated-badge", await (await app.SignInAsync("employee@example.com")).GetStringAsync("/"), StringComparison.Ordinal);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await Web.TokenAsync(admin, "/"),
            ["language"] = "fi",
        });
        await admin.PostAsync("/language", form);
        settings = WebUtility.HtmlDecode(await admin.GetStringAsync("/admin/settings"));
        Assert.Contains("isolated-badge\">Eristetty<", settings, StringComparison.Ordinal);
        Assert.Contains("ei avaa yhteyksiä ulospäin", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_connects_out_not_even_a_client_added_later_or_email()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        await using var app = new AppFactory { Settings = Everything(mailPort: port) };
        var clients = app.Services.GetRequiredService<IHttpClientFactory>();
        foreach (var name in new[] { SuiteBarClient.HttpClientName, EquipmentCheckout.HttpClientName, SuiteTaskClient.HttpClientName, WebhookDispatcher.ClientName, "a client added later" })
        {
            using var client = clients.CreateClient(name);
            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://127.0.0.1:{port}/")));
            Assert.Contains("Isolated mode", refused.Message, StringComparison.Ordinal);
        }

        // Email is off, so nothing is queued, and the transport would refuse too.
        Assert.False(app.Services.GetRequiredService<IOptions<EmailOptions>>().Value.Enabled);
        using var message = new MimeMessage();
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<IEmailTransport>().SendAsync(message, default));
        Assert.False(server.Pending());

        // The sign-in handlers have clients of their own, so they do not exist at all.
        Assert.Equal(["Cookies"], (await app.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync()).Select(s => s.Name));
    }

    [Fact]
    public async Task Webhooks_wait_and_api_keys_work()
    {
        await using var app = await TestApp.CreateAsync(new() { ["ISOLATED_MODE"] = "true" });
        var team = await app.TeamAsync("Warehouse");
        var admin = await app.UserAsync("Helen", UserRole.Admin);
        var author = await app.UserAsync("Anna", UserRole.Employee, team);
        var (endpoint, _) = await app.Integrations.CreateEndpointAsync(Actor.For(admin), "https://hooks.example.com/in", null, ["*"]);

        // Nothing new is queued, and what waited before the mode was turned on still waits.
        await app.SubmittedAsync(author, team);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.Equal(0, await db.WebhookDeliveries.CountAsync());
            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                EndpointId = endpoint.Id,
                EventId = Guid.NewGuid(),
                EventType = EventTypes.HandoverSubmitted,
                Payload = "{}",
                CreatedUtc = TestApp.StartTime.UtcDateTime,
                NextAttemptUtc = TestApp.StartTime.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, await app.Dispatcher.RunOnceAsync());
        Assert.Equal("webhook_isolated", (await Assert.ThrowsAsync<HandoverException>(() => app.Integrations.SendTestAsync(Actor.For(admin), endpoint.Id))).Key);
        Assert.Empty(app.Receiver.Requests);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var delivery = await db.WebhookDeliveries.SingleAsync();
            Assert.Equal((DeliveryStatus.Pending, 0), (delivery.Status, delivery.Attempts));
        }
    }

    [Fact]
    public async Task The_api_for_other_programs_works_and_the_page_says_that_webhooks_are_off()
    {
        await using var app = new AppFactory { Settings = Everything() };
        var client = await app.SignInAsync("admin@example.com");
        var page = await client.GetStringAsync("/admin/integrations");
        Assert.Contains("Webhooks are off in isolated mode", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"w-url\"", page, StringComparison.Ordinal);

        User admin;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync())
        {
            admin = await db.Users.SingleAsync(u => u.Role == UserRole.Admin);
        }
        var key = (await app.Services.GetRequiredService<IntegrationService>().CreateKeyAsync(Actor.For(admin), "Calendar", ApiScopes.Read)).Secret;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/handovers");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task When_everybody_used_single_sign_on_the_code_in_the_log_opens_the_setup()
    {
        await using var app = new AppFactory { Settings = Everything() };
        var client = app.Client();
        Assert.Equal("/login", (await client.GetAsync("/setup")).Headers.Location!.PathAndQuery);

        // The only administrator came from single sign-on, so nobody has a password that opens the settings.
        User ada;
        var databases = app.Services.GetRequiredService<IDbContextFactory<HandoverDbContext>>();
        await using (var db = await databases.CreateDbContextAsync())
        {
            await db.Users.Where(u => u.Role == UserRole.Admin).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Employee));
            ada = new User { Name = "Ada", Email = "ada@example.com", Role = UserRole.Admin, OidcSubject = "sub-ada", Locale = "en" };
            db.Users.Add(ada);
            await db.SaveChangesAsync();
        }
        Assert.Equal("/setup", (await client.GetAsync("/login")).Headers.Location!.PathAndQuery);

        async Task<HttpResponseMessage> SetUpAsync(string code)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "setup",
                ["__RequestVerificationToken"] = await Web.TokenAsync(client, "/setup"),
                ["Input.Code"] = code,
                ["Input.Name"] = "Somebody",
                ["Input.Email"] = "ADA@example.com",
                ["Input.Password"] = SampleData.Password,
            });
            return await client.PostAsync("/setup", form);
        }
        foreach (var wrong in new[] { "", "0123456789abcdef01234567" })
        {
            var refused = await SetUpAsync(wrong);
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("The code is not correct", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        await using (var db = await databases.CreateDbContextAsync())
        {
            Assert.False((await db.Users.SingleAsync(u => u.Id == ada.Id)).HasPassword);
        }

        // The code is in the log at the start of an app in this state.
        var log = new Lines();
        await using (var restarted = app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddLogging(l => l.AddProvider(log)))))
        {
            var code = restarted.Services.GetRequiredService<SetupCode>().Value;
            Assert.Single(log.All, l => l.Contains(code, StringComparison.Ordinal));
        }

        Assert.Equal(HttpStatusCode.Redirect, (await SetUpAsync(app.Services.GetRequiredService<SetupCode>().Value)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/settings")).StatusCode);
        await using (var db = await databases.CreateDbContextAsync())
        {
            var user = await db.Users.SingleAsync(u => u.Email == "ada@example.com");
            Assert.Equal((ada.Id, "Ada", "sub-ada", true), (user.Id, user.Name, user.OidcSubject, user.HasPassword));
            Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.Action == AuditActions.UserSaved && a.Target == $"user:{ada.Id}"));
        }

        // Now there is an administrator, so the page is closed.
        Assert.Equal("/login", (await app.Client().GetAsync("/setup")).Headers.Location!.PathAndQuery);
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            All.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
