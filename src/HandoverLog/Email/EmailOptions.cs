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

    public string FromName { get; set; } = "Handover Log";

    /// <summary>Public address of the application, used for links in the messages.</summary>
    public string? AppUrl { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}
