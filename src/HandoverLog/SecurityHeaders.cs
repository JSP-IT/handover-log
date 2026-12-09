using HandoverLog.Suite;

namespace HandoverLog;

/// <summary>
/// Security headers for every response: a strict Content Security Policy (no inline scripts or styles, no
/// third-party sources), no framing, no MIME sniffing, and no caching of signed-in pages. With single sign-on, forms
/// may also lead to the provider, because signing out continues there.
/// </summary>
public sealed class SecurityHeaders(RequestDelegate next, SuiteSettings suite)
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; " +
        "connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'self'; object-src 'none'";

    private readonly string policy = suite.Enabled
        ? ContentSecurityPolicy.Replace("form-action 'self'", $"form-action 'self' {suite.IssuerOrigin}", StringComparison.Ordinal)
        : ContentSecurityPolicy;

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = policy;
            headers.XFrameOptions = "DENY";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            if (context.Request.IsHttps)
            {
                headers.StrictTransportSecurity = "max-age=31536000";
            }
            if (context.User.Identity?.IsAuthenticated == true || context.Request.Path.StartsWithSegments("/feed"))
            {
                headers.CacheControl = "no-store, private";
            }
            return Task.CompletedTask;
        });
        return next(context);
    }
}
