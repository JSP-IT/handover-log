using System.Security.Cryptography;
using System.Text;

namespace HandoverLog.Integration;

/// <summary>
/// Standard Webhooks signatures with symmetric keys: <c>v1,&lt;base64 of HMAC-SHA256 over "id.timestamp.body"&gt;</c>.
/// A secret is shown as <c>whsec_</c> followed by the base64 of 24 to 64 random bytes.
/// </summary>
public static class WebhookSigner
{
    public const string SecretPrefix = "whsec_";

    /// <summary>A new secret of 32 random bytes, as <c>whsec_…</c>.</summary>
    public static string NewSecret() => SecretPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>The key bytes of a secret, with or without the <c>whsec_</c> prefix.</summary>
    public static byte[] KeyOf(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var key = Convert.FromBase64String(secret.StartsWith(SecretPrefix, StringComparison.Ordinal) ? secret[SecretPrefix.Length..] : secret);
        return key.Length is >= 24 and <= 64 ? key : throw new FormatException("A webhook secret has 24 to 64 bytes.");
    }

    /// <summary>The <c>webhook-signature</c> header value for one message.</summary>
    public static string Sign(byte[] key, string messageId, long timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(messageId);
        var prefix = Encoding.UTF8.GetBytes($"{messageId}.{timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture)}.");
        var content = new byte[prefix.Length + body.Length];
        prefix.CopyTo(content, 0);
        body.CopyTo(content.AsSpan(prefix.Length));
        return "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, content));
    }

    /// <summary>
    /// Whether one of the signatures in the header (separated by spaces) is valid for the message, compared in constant
    /// time. For receivers and tests; the timestamp tolerance is the receiver's business.
    /// </summary>
    public static bool Verify(byte[] key, string messageId, long timestamp, ReadOnlySpan<byte> body, string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var expected = Encoding.ASCII.GetBytes(Sign(key, messageId, timestamp, body));
        foreach (var candidate in header.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), expected))
            {
                return true;
            }
        }
        return false;
    }
}
