using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Seatline.Api.Demo;

namespace Seatline.Api.Auth;

/// <summary>Whose requests are counted together by a limit for signed-in users.</summary>
public static class RateLimitPartitions
{
    private const int Ipv6NetworkBytes = 8;

    /// <summary>
    /// The user, or the client address when nobody is signed in. Every visitor of a public demo shares the demo
    /// accounts, so there they are counted by account and address: one visitor cannot use up the others' requests.
    /// </summary>
    public static string ForUser(HttpContext context, DemoPrivacy privacy)
    {
        var address = context.Connection.RemoteIpAddress;
        if (!context.User.TryGetUserId(out var userId))
        {
            return $"ip:{address?.ToString() ?? "unknown"}";
        }

        return privacy.IsSharedAccount(context.User.FindFirstValue(JwtRegisteredClaimNames.Email))
            ? $"demo:{userId}:{Network(address)}"
            : $"user:{userId}";
    }

    /// <summary>
    /// An IPv4 address, or the /64 network of an IPv6 one: a single visitor usually has all of a /64, and changing
    /// address inside it must not give them a new limit.
    /// </summary>
    private static string Network(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6
            ? $"{Convert.ToHexString(address.GetAddressBytes(), 0, Ipv6NetworkBytes)}/64"
            : address.MapToIPv4().ToString();
    }
}
