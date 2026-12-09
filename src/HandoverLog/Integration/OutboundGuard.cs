using System.Net;
using System.Net.Sockets;

namespace HandoverLog.Integration;

/// <summary>
/// Protection of webhook deliveries against server-side request forgery: only <c>https</c> addresses, and connections
/// only to public addresses. Loopback, link-local (including cloud metadata services), multicast and unspecified
/// addresses are always refused; private networks (10/8, 172.16/12, 192.168/16, 100.64/10, fc00::/7) only when
/// <c>Webhooks:AllowPrivateNetworks</c> is true, for a receiver inside the organisation's own network. The address is
/// checked after the name is resolved, at every connection, so a name that later points elsewhere is refused too.
/// </summary>
public sealed class OutboundGuard(bool allowPrivateNetworks)
{
    public bool AllowPrivateNetworks { get; } = allowPrivateNetworks;

    /// <summary>Whether the address of a webhook endpoint may be saved: an absolute https URL without user information.</summary>
    public bool IsAllowedUrl(string? url)
    {
        if (url is null || url.Length > 500 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) || IsAllowed(address);
    }

    public bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
        {
            return false;
        }
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (bytes[0] == 0 || bytes[0] >= 224 || (bytes[0] == 169 && bytes[1] == 254))
            {
                return false;
            }
            var isPrivate = bytes[0] == 10 || (bytes[0] == 172 && (bytes[1] & 0xF0) == 16) || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 100 && (bytes[1] & 0xC0) == 64);
            return !isPrivate || AllowPrivateNetworks;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal)
            {
                return false;
            }
            // Unique local addresses, which also hold the metadata service of some clouds (fd00:ec2::254).
            var uniqueLocal = (bytes[0] & 0xFE) == 0xFC;
            return !uniqueLocal || AllowPrivateNetworks;
        }
        return false;
    }

    /// <summary>The handler of the webhook client: no redirects, no proxy, and connections only to allowed addresses.</summary>
    public SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(IsAllowed).ToList();
            if (allowed.Count == 0)
            {
                throw new HttpRequestException($"The address of {context.DnsEndPoint.Host} is not allowed for webhooks.");
            }
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed.ToArray(), context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}
