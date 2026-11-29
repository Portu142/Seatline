using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Builds a <c>Stripe-Signature</c> header the way Stripe signs webhook deliveries (scheme v1).</summary>
public static class StripeSignature
{
    public static string Header(string payload, string secret, DateTimeOffset at)
    {
        var unix = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{unix}.{payload}"));
        return $"t={unix},v1={Convert.ToHexStringLower(hash)}";
    }
}
