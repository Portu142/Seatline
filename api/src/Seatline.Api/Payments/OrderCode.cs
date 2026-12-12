namespace Seatline.Api.Payments;

/// <summary>
/// The purchase code staff and customers quote: the last 8 hex digits of the order id, upper case. The first digits of
/// a version 7 id are a timestamp shared by every order created in the same minute, so the tail is used.
/// </summary>
public static class OrderCode
{
    private const int Length = 8;

    public static string For(Guid orderId) => orderId.ToString("N")[^Length..].ToUpperInvariant();

    /// <summary>Accepts exactly 8 hex digits in any case, surrounding spaces ignored; <paramref name="code"/> is the upper-case form.</summary>
    public static bool TryNormalize(string? input, out string code)
    {
        var trimmed = input?.Trim();
        if (trimmed is { Length: Length } && trimmed.All(Uri.IsHexDigit))
        {
            code = trimmed.ToUpperInvariant();
            return true;
        }

        code = "";
        return false;
    }
}
