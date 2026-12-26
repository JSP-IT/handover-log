namespace HandoverLog.Email;

public enum SmtpSecurity
{
    /// <summary>STARTTLS when the server offers it (port 587).</summary>
    Auto,

    /// <summary>Require STARTTLS.</summary>
    StartTls,

    /// <summary>TLS from the start (port 465).</summary>
    SslOnConnect,

    /// <summary>No encryption, for a local relay only.</summary>
    None,
}

/// <summary>SMTP settings ("Email" section, or Email__Host and so on as environment variables).</summary>
public sealed class EmailOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public SmtpSecurity Security { get; set; } = SmtpSecurity.Auto;

    public string? Username { get; set; }

    public string? Password { get; set; }

    public string? From { get; set; }

    /// <summary>The sender's name; when empty, the name of the app in the language of the person who gets the message.</summary>
    public string? FromName { get; set; }

    /// <summary>Public address of the application, used for links in the messages.</summary>
    public string? AppUrl { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);

    /// <summary>
    /// The SMTP password from the file named by Email:Password_FILE (Email__Password_FILE), as OIDC_CLIENT_SECRET_FILE
    /// works: read once at the start and trimmed, and only when Email:Password itself is empty. Null when there is no
    /// file to read. Throws when the file cannot be read, so that the app does not start with email half configured.
    /// </summary>
    public static string? PasswordFromFile(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var file = configuration["Email:Password_FILE"]?.Trim() ?? "";
        if (file.Length == 0 || !string.IsNullOrWhiteSpace(configuration["Email:Password"]))
        {
            return null;
        }
        try
        {
            return File.ReadAllText(file).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Invalid configuration: Email__Password_FILE cannot be read: {e.Message}.", e);
        }
    }
}
