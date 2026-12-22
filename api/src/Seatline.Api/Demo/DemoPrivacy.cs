using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;

namespace Seatline.Api.Demo;

/// <summary>
/// What a public demo keeps from visitors, who all share the box office account. With the mode off nothing is hidden or
/// reserved.
/// </summary>
public sealed class DemoPrivacy(IOptions<DemoOptions> options)
{
    /// <summary>The domain of the made-up addresses in the demo sales.</summary>
    public const string SeededDomain = "@seatline.invalid";

    public bool Public => options.Value.Public;

    /// <summary>
    /// <paramref name="email"/> as the box office may see it: demo accounts and seeded addresses whole, any other as
    /// its first character, "•••" and the domain ("•••@domain" when there is only one character).
    /// </summary>
    [return: NotNullIfNotNull(nameof(email))]
    public string? Show(string? email)
    {
        if (email is null || !Public || IsDemoAccount(email)
            || email.EndsWith(SeededDomain, StringComparison.OrdinalIgnoreCase))
        {
            return email;
        }

        var at = email.LastIndexOf('@');
        Rune.DecodeFromUtf16(email, out var first, out var length);
        return at < 0 ? "•••" : $"{(at > length ? first.ToString() : "")}•••{email[at..]}";
    }

    /// <summary>Whether the address is one of the demo accounts', whatever its case.</summary>
    public static bool IsDemoAccount(string? email) =>
        DatabaseInitializer.DemoAccounts.Any(a => string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase));
}
