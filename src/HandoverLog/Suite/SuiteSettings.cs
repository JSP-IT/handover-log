namespace HandoverLog.Suite;

/// <summary>
/// Single sign-on and JSP-IT Business Suite settings (integration contract 1). They are plain configuration keys, so
/// the environment variables have the same names as in every other app of the suite: OIDC_ISSUER, OIDC_CLIENT_ID,
/// OIDC_CLIENT_SECRET (or OIDC_CLIENT_SECRET_FILE), OIDC_PROVIDER_NAME, AUTH_LOCAL_LOGIN, SUITE_URL, SUITE_INTERNAL_URL,
/// PUBLIC_URL, SUITE_EQUIPMENT_URL and SUITE_TASK_URLS. The public address may also come from Email:AppUrl, which the
/// email links already use.
/// </summary>
public sealed class SuiteSettings
{
    /// <summary>The client id at the provider when OIDC_CLIENT_ID is not set: the repository name.</summary>
    public const string DefaultClientId = "handover-log";

    /// <summary>The settings that isolated mode ignores, for the note in the log.</summary>
    private static readonly string[] Outbound =
    [
        "OIDC_ISSUER", "OIDC_CLIENT_ID", "OIDC_CLIENT_SECRET", "OIDC_CLIENT_SECRET_FILE", "OIDC_PROVIDER_NAME",
        "SUITE_URL", "SUITE_INTERNAL_URL", "SUITE_EQUIPMENT_URL", "SUITE_TASK_URLS", "Email:Host", "Email:Username",
        "Email:Password", "Email:Password_FILE", "Email:From",
    ];

    /// <summary>
    /// ISOLATED_MODE: the app opens no outbound connections at all and works with its own accounts. It wins over every
    /// setting that would connect out: those are then read as empty.
    /// </summary>
    public bool Isolated { get; init; }

    /// <summary>The names of the settings that were given but are ignored in isolated mode.</summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];

    /// <summary>The issuer URL without a trailing slash, or empty when single sign-on is off.</summary>
    public string Issuer { get; init; } = "";

    public string ClientId { get; init; } = DefaultClientId;

    public string ClientSecret { get; init; } = "";

    /// <summary>Name on the single sign-on button, or empty for a generic text.</summary>
    public string ProviderName { get; init; } = "";

    /// <summary>The AUTH_LOCAL_LOGIN setting as given. Use <see cref="LocalLogin"/> to decide.</summary>
    public bool AllowLocalLogin { get; init; } = true;

    /// <summary>The suite dashboard, linked from the header, or empty.</summary>
    public string SuiteUrl { get; init; } = "";

    /// <summary>
    /// The dashboard's address for calls from the server (the suite bar), such as <c>http://portal:8080</c>, or empty to
    /// call <see cref="SuiteUrl"/>.
    /// </summary>
    public string SuiteInternalUrl { get; init; } = "";

    /// <summary>The public base URL of the app without a trailing slash, or empty.</summary>
    public string PublicUrl { get; init; } = "";

    /// <summary>
    /// The internal base URL of Equipment Checkout without a trailing slash, or empty. A handover's page then offers to
    /// report broken and missing equipment there, with the signed-in person's own access token.
    /// </summary>
    public string EquipmentUrl { get; init; } = "";

    /// <summary>
    /// The internal base URLs of the apps that take tasks (SUITE_TASK_URLS, comma-separated), such as Business
    /// Checklists and Employee Onboarding, without trailing slashes; empty when not set. A follow-up can then be sent
    /// there as a task, with the signed-in person's own access token.
    /// </summary>
    public IReadOnlyList<string> TaskUrls { get; init; } = [];

    /// <summary>Single sign-on is on.</summary>
    public bool Enabled => Issuer.Length > 0;

    /// <summary>Equipment problems are reported to Equipment Checkout: SUITE_EQUIPMENT_URL is set and single sign-on is on.</summary>
    public bool EquipmentEnabled => Enabled && EquipmentUrl.Length > 0;

    /// <summary>Follow-ups can be sent as tasks to other apps: SUITE_TASK_URLS is set and single sign-on is on.</summary>
    public bool TasksEnabled => Enabled && TaskUrls.Count > 0;

    /// <summary>
    /// The suite bar (the bell with the person's unread notifications and the administrators' messages) is shown:
    /// SUITE_URL is set and single sign-on is on.
    /// </summary>
    public bool SuiteBarEnabled => Enabled && SuiteUrl.Length > 0;

    /// <summary>A single sign-on session keeps its tokens on the server: for Equipment Checkout, for tasks or for the suite bar.</summary>
    public bool KeepsTokens => EquipmentEnabled || TasksEnabled || SuiteBarEnabled;

    /// <summary>The dashboard's address for calls from the server: SUITE_INTERNAL_URL, or SUITE_URL without it.</summary>
    public string SuiteApiUrl => SuiteInternalUrl.Length > 0 ? SuiteInternalUrl : SuiteUrl;

    /// <summary>Password sign-in, the first-run setup page and password management are available.</summary>
    public bool LocalLogin => !Enabled || AllowLocalLogin;

    public string RedirectUri => PublicUrl + "/auth/oidc/callback";

    public string PostLogoutRedirectUri => PublicUrl + "/";

    /// <summary>Scheme and host of the issuer, for the Content Security Policy, or empty.</summary>
    public string IssuerOrigin => Enabled ? new Uri(Issuer).GetLeftPart(UriPartial.Authority) : "";

    /// <summary>Reads and checks the settings. Throws with every problem at once when they are inconsistent.</summary>
    public static SuiteSettings Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string Get(string key) => configuration[key]?.Trim() ?? "";
        var errors = new List<string>();
        var publicUrl = Get("PUBLIC_URL");
        if (publicUrl.Length == 0)
        {
            publicUrl = Get("Email:AppUrl");
        }

        // A typing error stops the start, so that it never leaves an installation connecting out.
        var isolated = false;
        var isolatedText = Get("ISOLATED_MODE");
        if (isolatedText.Length > 0 && !bool.TryParse(isolatedText, out isolated))
        {
            errors.Add("ISOLATED_MODE must be true or false");
        }
        if (isolated)
        {
            var ignored = Outbound.Where(k => Get(k).Length > 0).Select(k => k.Replace(":", "__", StringComparison.Ordinal)).ToList();
            if (bool.TryParse(Get("AUTH_LOCAL_LOGIN"), out var passwords) && !passwords)
            {
                ignored.Add("AUTH_LOCAL_LOGIN");
            }
            if (configuration.GetValue("Webhooks:AllowPrivateNetworks", false))
            {
                ignored.Add("Webhooks__AllowPrivateNetworks");
            }
            return new SuiteSettings { Isolated = true, Ignored = ignored, PublicUrl = publicUrl.TrimEnd('/') };
        }

        var secret = Get("OIDC_CLIENT_SECRET");
        var secretFile = Get("OIDC_CLIENT_SECRET_FILE");
        if (secret.Length == 0 && secretFile.Length > 0)
        {
            try
            {
                secret = File.ReadAllText(secretFile).Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"OIDC_CLIENT_SECRET_FILE cannot be read: {e.Message}");
            }
        }

        var localLogin = true;
        var localLoginText = Get("AUTH_LOCAL_LOGIN");
        if (localLoginText.Length > 0 && !bool.TryParse(localLoginText, out localLogin))
        {
            errors.Add("AUTH_LOCAL_LOGIN must be true or false");
            localLogin = true;
        }

        var clientId = Get("OIDC_CLIENT_ID");

        var equipmentUrls = SplitUrls(Get("SUITE_EQUIPMENT_URL"));
        if (equipmentUrls.Count > 1)
        {
            errors.Add("SUITE_EQUIPMENT_URL takes the address of one Equipment Checkout");
        }

        var settings = new SuiteSettings
        {
            Issuer = Get("OIDC_ISSUER").TrimEnd('/'),
            ClientId = clientId.Length > 0 ? clientId : DefaultClientId,
            ClientSecret = secret,
            ProviderName = Get("OIDC_PROVIDER_NAME"),
            AllowLocalLogin = localLogin,
            SuiteUrl = Get("SUITE_URL").TrimEnd('/'),
            SuiteInternalUrl = Get("SUITE_INTERNAL_URL").TrimEnd('/'),
            PublicUrl = publicUrl.TrimEnd('/'),
            EquipmentUrl = equipmentUrls.Count > 0 ? equipmentUrls[0] : "",
            TaskUrls = [.. SplitUrls(Get("SUITE_TASK_URLS")).Distinct(StringComparer.OrdinalIgnoreCase)],
        };

        if (settings.Enabled)
        {
            if (!IsHttpUrl(settings.Issuer))
            {
                errors.Add("OIDC_ISSUER must start with https:// or http://");
            }
            if (settings.PublicUrl.Length == 0)
            {
                errors.Add("PUBLIC_URL (or Email__AppUrl) is required with OIDC_ISSUER: the sign-in redirect address is built from it");
            }
            if (settings.ClientSecret.Length == 0)
            {
                errors.Add("OIDC_CLIENT_SECRET (or OIDC_CLIENT_SECRET_FILE) is required with OIDC_ISSUER");
            }
        }
        else if (!localLogin)
        {
            errors.Add("AUTH_LOCAL_LOGIN=false needs single sign-on: set OIDC_ISSUER");
        }

        if (settings.Enabled && settings.PublicUrl.Length > 0 && !IsHttpUrl(settings.PublicUrl))
        {
            errors.Add("PUBLIC_URL (or Email__AppUrl) must start with https:// or http://");
        }
        if (settings.SuiteUrl.Length > 0 && !IsHttpUrl(settings.SuiteUrl))
        {
            errors.Add("SUITE_URL must start with https:// or http://");
        }
        if (settings.SuiteInternalUrl.Length > 0 && !IsHttpUrl(settings.SuiteInternalUrl))
        {
            errors.Add("SUITE_INTERNAL_URL must start with https:// or http://");
        }
        if (settings.EquipmentUrl.Length > 0 && !IsHttpUrl(settings.EquipmentUrl))
        {
            errors.Add("SUITE_EQUIPMENT_URL must start with https:// or http://");
        }
        if (settings.TaskUrls.Any(u => !IsHttpUrl(u)))
        {
            errors.Add("SUITE_TASK_URLS must be addresses that start with https:// or http://, separated by commas");
        }

        return errors.Count == 0 ? settings : throw new InvalidOperationException("Invalid configuration: " + string.Join("; ", errors) + ".");
    }

    /// <summary>Comma-separated base URLs, trimmed, without trailing slashes and without empty entries.</summary>
    public static List<string> SplitUrls(string value) =>
        [.. (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(u => u.TrimEnd('/')).Where(u => u.Length > 0)];

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
