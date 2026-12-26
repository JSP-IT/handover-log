using System.Threading.RateLimiting;
using HandoverLog;
using HandoverLog.Auth;
using HandoverLog.Components;
using HandoverLog.Data;
using HandoverLog.Email;
using HandoverLog.Handovers;
using HandoverLog.Integration;
using HandoverLog.Localization;
using HandoverLog.Suite;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;

// The container health check runs the application binary with this argument (the image has no shell or curl).
if (args is ["--health-check", ..])
{
    return await HealthCheck.RunAsync(args.Length > 1 ? args[1] : "http://127.0.0.1:8080/health");
}

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var suite = SuiteSettings.Load(config);
var secureCookies = config.GetValue("Security:SecureCookies", false);
var trustedNetworks = TrustedNetworks.Read(config);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHandoverDatabase(config);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<HandoverChanges>();
builder.Services.AddSingleton<IEventOutbox, WebhookOutbox>();
builder.Services.AddSingleton<HandoverService>();
builder.Services.AddSingleton<AdminService>();
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<SetupCode>();
builder.Services.AddSingleton<Text>();
builder.Services.AddSingleton(suite);
// Every HTTP client goes through the gate, which refuses in isolated mode.
builder.Services.ConfigureHttpClientDefaults(client => client.AddHttpMessageHandler(() => new OutboundGate(suite)));
builder.Services.AddSingleton<RetentionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());

// The integration API and webhooks. Nothing is sent until an administrator adds a webhook endpoint.
var outboundGuard = new OutboundGuard(config.GetValue("Webhooks:AllowPrivateNetworks", false));
builder.Services.AddSingleton(outboundGuard);
builder.Services.AddSingleton<IdempotencyStore>();
builder.Services.AddSingleton<IntegrationService>();
builder.Services.AddHttpClient(WebhookDispatcher.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(outboundGuard.CreateHandler);
builder.Services.AddSingleton<WebhookDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WebhookDispatcher>());

// Calls to other apps of JSP-IT Business Suite as the signed-in person (only with single sign-on, and
// SUITE_EQUIPMENT_URL, SUITE_TASK_URLS or SUITE_URL): the person's tokens stay on the server.
builder.Services.AddSingleton<SuiteTokenStore>();
builder.Services.AddHttpClient(EquipmentCheckout.HttpClientName, client => client.Timeout = SuiteTokenStore.CallTimeout);
builder.Services.AddSingleton<EquipmentCheckout>();
builder.Services.AddSingleton<EquipmentProblemService>();
builder.Services.AddHttpClient(SuiteTaskClient.HttpClientName, client => client.Timeout = SuiteTokenStore.CallTimeout);
builder.Services.AddSingleton<SuiteTaskClient>();
builder.Services.AddSingleton<FollowUpTaskService>();
builder.Services.AddHttpClient(SuiteBarClient.HttpClientName, client => client.Timeout = SuiteBarClient.Timeout);
builder.Services.AddSingleton<SuiteBarClient>();

builder.Services.Configure<EmailOptions>(config.GetSection("Email"));
if (!suite.Isolated && EmailOptions.PasswordFromFile(config) is { } smtpPassword)
{
    builder.Services.PostConfigure<EmailOptions>(options => options.Password = smtpPassword);
}
if (suite.Isolated)
{
    // Without a server email is off everywhere: nothing is queued, and turning the mode off sends no backlog.
    builder.Services.PostConfigure<EmailOptions>(options => options.Host = null);
    builder.Services.AddSingleton<IEmailTransport, RefusingTransport>();
}
else
{
    builder.Services.AddSingleton<IEmailTransport, SmtpTransport>();
}
builder.Services.AddSingleton<EmailNotifier>();
builder.Services.AddSingleton<IHandoverNotifier>(sp => sp.GetRequiredService<EmailNotifier>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailNotifier>());

var dataProtection = builder.Services.AddDataProtection().SetApplicationName("handover-log");
var keysPath = config["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}

var authentication = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "hl.auth";
        options.Cookie.HttpOnly = true;
        // With single sign-on the browser comes back from the provider in a cross-site navigation, which does not
        // carry SameSite=Strict cookies. Lax still keeps the cookie out of cross-site posts and subrequests.
        options.Cookie.SameSite = suite.Enabled ? SameSiteMode.Lax : SameSiteMode.Strict;
        options.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(config.GetValue("Security:SessionMinutes", 480));
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.Events.OnValidatePrincipal = async context =>
        {
            var accounts = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
            BackchannelLogout.NameSession(context.Principal, context.Properties);
            if (context.Principal is null || await accounts.ValidateAsync(context.Principal, context.HttpContext.RequestAborted) is null)
            {
                context.HttpContext.RequestServices.GetRequiredService<SuiteTokenStore>().Remove(context.Principal);
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
        // Signed-in users without permission get a plain 403 page instead of a redirect.
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
if (suite.Enabled)
{
    authentication.AddSingleSignOn(suite, secureCookies);
}
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingAuthStateProvider>();

var signInLimit = config.GetValue("Security:SignInAttemptsPerMinute", 10);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Sign-in and first-run setup: a limited number of form posts per minute per client address.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        HttpMethods.IsPost(context.Request.Method)
        && (context.Request.Path.StartsWithSegments("/login") || context.Request.Path.StartsWithSegments("/setup"))
            ? RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = signInLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter("none"));
});

builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in (config["Security:TrustedProxies"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (System.Net.IPAddress.TryParse(proxy, out var address))
        {
            options.KnownProxies.Add(address);
        }
    }
    // Proxies in an address range, such as a container network: a comma-separated list or an array of CIDR ranges.
    foreach (var range in trustedNetworks)
    {
        options.KnownIPNetworks.Add(range);
    }
});

var app = builder.Build();

await Startup.PrepareDatabaseAsync(app.Services, config);
if (suite.Isolated)
{
    Log.Isolated(app.Logger, suite.Ignored.Count > 0 ? string.Join(", ", suite.Ignored) : "none");
    if (await app.Services.GetRequiredService<AccountService>().SetupStateAsync(isolated: true) == SetupState.Code)
    {
        Log.SetupCode(app.Logger, app.Services.GetRequiredService<SetupCode>().Value);
    }
}

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
}
app.UseMiddleware<SecurityHeaders>();
// Friendly pages for errors of page loads. Re-executing a form post would run the page's antiforgery check again
// and turn, for example, "429 Too Many Requests" into "400 Bad Request", so other methods keep the plain status, and
// so does the API, which answers with problem details.
app.UseStatusCodePagesWithReExecute("/status/{0}", createScopeForStatusCodePages: true);
app.Use((context, next) =>
{
    var plain = (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        || context.Request.Path.StartsWithSegments("/api");
    if (plain && context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
    {
        statusCodePages.Enabled = false;
    }
    return next(context);
});

app.UseLocalLoginGuard(suite);
app.UseAuthentication();

// After authentication, so that the signed-in user's own language is known.
var defaultLanguage = Text.Normalize(config["App:DefaultLanguage"] ?? "fi");
app.UseRequestLocalization(options =>
{
    var cultures = Text.Languages.Select(Text.Culture).ToList();
    options.DefaultRequestCulture = new RequestCulture(Text.Culture(defaultLanguage));
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    options.RequestCultureProviders = [new LanguageProvider()];
});

app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapHealthChecks("/health");
Endpoints.Map(app);
HandoverLog.Reports.ReportEndpoints.Map(app);
app.MapSingleSignOn();
app.MapApi();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;

/// <summary>Makes the Program class visible to the integration tests.</summary>
public partial class Program;
