using System.Security.Cryptography;
using System.Text;

namespace HandoverLog.Auth;

/// <summary>Whether the setup page is open.</summary>
public enum SetupState
{
    /// <summary>Closed: there is an administrator.</summary>
    Done,

    /// <summary>The first run: there are no users yet.</summary>
    First,

    /// <summary>Isolated mode, and no administrator can sign in with a password: open with the code of the server's log.</summary>
    Code,
}

/// <summary>
/// The code that the setup page asks for when the app has data already. Only a person who can read the server's log knows
/// it, so nobody else can become the administrator. It changes at every start.
/// </summary>
public sealed class SetupCode
{
    public string Value { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    public bool Matches(string? code) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes((code ?? "").Trim()), Encoding.UTF8.GetBytes(Value));
}
