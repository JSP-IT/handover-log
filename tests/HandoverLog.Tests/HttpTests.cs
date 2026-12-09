using System.Net;
using System.Text.RegularExpressions;
using HandoverLog.Data;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HandoverLog.Tests;

/// <summary>The running application with the sample data, on a database of its own.</summary>
public class AppFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> database;
    private readonly string? sqlitePath;

    public AppFactory()
    {
        database = TestApp.NewDatabase(out var path);
        sqlitePath = path;
    }

    /// <summary>The tests sign in many times from the same address.</summary>
    protected virtual int SignInAttemptsPerMinute => 1000;

    /// <summary>More configuration, such as the single sign-on settings (OIDC_ISSUER and so on).</summary>
    public IDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Test services in place of real ones, such as a webhook receiver.</summary>
    public Action<IServiceCollection>? TestServices { get; init; }

    /// <summary>A fake single sign-on provider that answers the app's back-channel requests in memory.</summary>
    public FakeOidcProvider? Provider { get; init; }

    /// <summary>Add the sample data at the start (the default), or start with an empty database.</summary>
    public bool SampleData { get; init; } = true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        foreach (var (key, value) in database)
        {
            builder.UseSetting(key, value);
        }
        builder.UseSetting("Seed:SampleData", SampleData ? "true" : "false");
        builder.UseSetting("App:DefaultLanguage", "en");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Security:SignInAttemptsPerMinute", SignInAttemptsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            if (Provider is { } provider)
            {
                services.Configure<OpenIdConnectOptions>(SingleSignOn.Scheme, o => o.BackchannelHttpHandler = provider);
                services.Configure<JwtBearerOptions>(SingleSignOn.BearerScheme, o => o.BackchannelHttpHandler = provider);
            }
            TestServices?.Invoke(services);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        if (TestApp.UsesPostgres)
        {
            await using var db = await Services!.GetRequiredService<IDbContextFactory<HandoverDbContext>>().CreateDbContextAsync();
            await db.Database.EnsureDeletedAsync();
        }
        await base.DisposeAsync();
        if (sqlitePath is not null)
        {
            foreach (var file in new[] { sqlitePath, sqlitePath + "-wal", sqlitePath + "-shm" })
            {
                File.Delete(file);
            }
        }
        GC.SuppressFinalize(this);
    }
}

public static partial class Web
{
    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    public static HttpClient Client(this AppFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public static async Task<HttpClient> SignInAsync(this AppFactory factory, string email)
    {
        var client = factory.Client();
        var response = await SignInAsync(client, email, SampleData.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    public static async Task<string> TokenAsync(HttpClient client, string url)
    {
        var page = await client.GetStringAsync(url);
        var token = Antiforgery().Match(page).Groups[1].Value;
        Assert.NotEmpty(token);
        return token;
    }

    public static async Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password)
    {
        var token = await TokenAsync(client, "/login");
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = token,
            ["Input.Email"] = email,
            ["Input.Password"] = password,
        });
        return await client.PostAsync("/login", form);
    }
}

public sealed class HttpTests(AppFactory factory) : IClassFixture<AppFactory>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/history")]
    [InlineData("/follow-ups")]
    [InlineData("/handovers/new")]
    [InlineData("/handovers/1")]
    [InlineData("/admin/users")]
    public async Task Pages_require_signing_in(string url)
    {
        var response = await factory.Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_password_does_not_sign_in()
    {
        var client = factory.Client();

        var response = await Web.SignInAsync(client, "employee@example.com", "not-the-password");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The email address or password is wrong.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Employees_can_use_the_handover_pages()
    {
        var client = await factory.SignInAsync("employee@example.com");

        foreach (var url in new[] { "/", "/history", "/history?q=door&status=acknowledged", "/follow-ups", "/handovers/new", "/account" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
        }
        var inbox = await client.GetStringAsync("/");
        Assert.Contains("To acknowledge", inbox, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/admin/teams")]
    [InlineData("/admin/templates")]
    [InlineData("/admin/users")]
    [InlineData("/admin/settings")]
    [InlineData("/admin/audit")]
    [InlineData("/admin/users/1/data.json")]
    public async Task Employees_are_forbidden_from_administration(string url)
    {
        var client = await factory.SignInAsync("employee@example.com");

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/admin/users")]
    [InlineData("/admin/settings")]
    [InlineData("/admin/audit")]
    public async Task Supervisors_manage_teams_but_not_users_or_settings(string url)
    {
        var client = await factory.SignInAsync("supervisor@example.com");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/teams")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/templates/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Admins_can_open_administration()
    {
        var client = await factory.SignInAsync("admin@example.com");

        foreach (var url in new[] { "/admin/teams", "/admin/teams/1", "/admin/templates", "/admin/templates/new", "/admin/users", "/admin/users/2",
            "/admin/settings", "/admin/audit", "/history" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task A_handover_page_shows_its_sections_and_trail()
    {
        var client = await factory.SignInAsync("supervisor@example.com");

        var page = await client.GetStringAsync("/handovers/1");

        Assert.Contains("Situation at the end of the shift", page, StringComparison.Ordinal);
        Assert.Contains("History of this handover", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Personal_data_export_contains_only_the_signed_in_user()
    {
        var client = await factory.SignInAsync("employee@example.com");

        var json = await client.GetStringAsync("/account/data.json");

        Assert.Contains("employee@example.com", json, StringComparison.Ordinal);
        Assert.DoesNotContain("admin@example.com", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PasswordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"handovers\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_signed_in_users_language_wins_over_the_browsers()
    {
        var client = factory.Client();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fi-FI");
        Assert.Contains("<html lang=\"fi\"", await client.GetStringAsync("/login"), StringComparison.Ordinal);
        Assert.Contains("Kirjaudu", await client.GetStringAsync("/login"), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await Web.SignInAsync(client, "employee@example.com", SampleData.Password)).StatusCode);
        var page = await client.GetStringAsync("/history");

        Assert.Contains("<html lang=\"en\"", page, StringComparison.Ordinal);
        Assert.Contains("Every handover in order", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Form_posts_without_the_antiforgery_token_are_refused()
    {
        var client = await factory.SignInAsync("employee@example.com");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["language"] = "fi" });
        var response = await client.PostAsync("/language", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/logout", null)).StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var response = await factory.Client().GetAsync("/login");

        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task The_session_cookie_is_http_only_and_same_site()
    {
        var client = factory.Client();
        var response = await Web.SignInAsync(client, "employee@example.com", SampleData.Password);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("hl.auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Health_endpoint_reports_healthy()
    {
        var response = await factory.Client().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

public sealed class StrictAppFactory : AppFactory
{
    protected override int SignInAttemptsPerMinute => 3;
}

public sealed class RateLimitTests(StrictAppFactory factory) : IClassFixture<StrictAppFactory>
{
    [Fact]
    public async Task Too_many_sign_in_attempts_are_refused()
    {
        var client = factory.Client();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Input.Email"] = "x@example.com" });
            statuses.Add((await client.PostAsync("/login", form)).StatusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses.Take(3));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}
