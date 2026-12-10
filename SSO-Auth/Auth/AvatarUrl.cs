using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.SSO_Auth.Auth;

/// <summary>
/// Builds and fetches avatar URLs from <c>AvatarUrlFormat</c>. Claim values come from the identity
/// provider and, for many providers, from the user, so each value is URL-encoded, only https URLs are
/// fetched, and private, loopback and link-local destinations are refused at connect time.
/// </summary>
internal static class AvatarUrl
{
    /// <summary>The largest avatar accepted, in bytes.</summary>
    internal const int MaxAvatarBytes = 5 * 1024 * 1024;

    /// <summary>
    /// Substitutes the <c>@{claim}</c> placeholders in the format with URL-encoded claim values.
    /// </summary>
    /// <param name="format">The configured format, for example <c>https://example.org/avatar/@{sub}.png</c>.</param>
    /// <param name="claims">The user's claims.</param>
    /// <returns>The avatar URL, or null when it is not an absolute https URL to a public host.</returns>
    internal static Uri Build(string format, IEnumerable<Claim> claims)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return null;
        }

        string url = (claims ?? Enumerable.Empty<Claim>()).Aggregate(
            format.Trim(),
            (s, claim) =>
            {
                string placeholder = "@{" + claim.Type + "}";
                return s.Contains(placeholder, StringComparison.Ordinal)
                    ? s.Replace(placeholder, Uri.EscapeDataString(claim.Value ?? string.Empty), StringComparison.Ordinal)
                    : s;
            });

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var literal) && !IsPublic(literal))
        {
            return null;
        }

        if (string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase)
            || uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return uri;
    }

    /// <summary>
    /// Answers whether an address is a public unicast destination.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns>False for loopback, private, link-local, unique-local, CGNAT, multicast and unspecified addresses.</returns>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address)
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.Broadcast))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return !(b[0] == 0
                || b[0] == 10
                || b[0] == 127
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19))
                || b[0] >= 224);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = address.GetAddressBytes();
            return !(address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || (b[0] & 0xfe) == 0xfc // fc00::/7 unique local
                || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b)); // 64:ff9b::/96 NAT64
        }

        return false;
    }

    /// <summary>
    /// Creates the handler avatar downloads use: no proxy, no redirects, and a connect step that
    /// refuses every non-public address the name resolves to, so a DNS answer that changes after
    /// <see cref="Build"/> can't reach the server's own network.
    /// </summary>
    /// <returns>The handler.</returns>
    internal static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = ConnectPublicAsync,
        };
    }

    private static async ValueTask<System.IO.Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = IPAddress.TryParse(context.DnsEndPoint.Host.Trim('[', ']'), out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);

        IPAddress[] allowed = addresses.Where(IsPublic).ToArray();
        if (allowed.Length == 0 || allowed.Length != addresses.Length)
        {
            throw new HttpRequestException($"Refusing to fetch an avatar from {context.DnsEndPoint.Host}: it resolves to a non-public address.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
