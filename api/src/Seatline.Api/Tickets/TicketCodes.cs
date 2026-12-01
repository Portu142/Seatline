using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Seatline.Api.Tickets;

/// <summary>
/// Creates and verifies the code printed in a ticket's QR: <c>SL1.{ticketId:N}.{signature}</c>, where the signature is
/// base64url (no padding) of HMAC-SHA256 over the UTF-8 bytes of <c>SL1.{ticketId:N}</c>. The code carries only the
/// version and the ticket id; seat, screening and status are looked up at the door, so there is nothing to edit.
/// </summary>
public sealed class TicketCodes(IOptions<TicketOptions> options)
{
    private const string Version = "SL1";
    private const int IdChars = 32; // Guid "N" format
    private const int SignatureChars = 43; // base64url of a 32-byte HMAC-SHA256 without padding

    private readonly byte[] _key = Encoding.UTF8.GetBytes(options.Value.SigningKey);

    public string Create(Guid ticketId)
    {
        var payload = Payload(ticketId);
        return $"{payload}.{Signature(payload)}";
    }

    /// <summary>True only for a well-formed code of the current version whose signature matches its ticket id.</summary>
    public bool TryVerify(string? code, out Guid ticketId)
    {
        ticketId = Guid.Empty;
        if (code is null)
        {
            return false;
        }

        var parts = code.Split('.');
        if (parts.Length != 3
            || !string.Equals(parts[0], Version, StringComparison.Ordinal)
            || parts[1].Length != IdChars
            || !Guid.TryParseExact(parts[1], "N", out var id)
            || parts[2].Length != SignatureChars)
        {
            return false;
        }

        // The expected code is rebuilt from the canonical id, so an upper-case id or a signature that only differs in
        // unused base64 bits does not verify either. Both sides are ASCII of equal length.
        var expected = Encoding.ASCII.GetBytes(Create(id));
        var actual = Encoding.UTF8.GetBytes(code);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return false;
        }

        ticketId = id;
        return true;
    }

    private static string Payload(Guid ticketId) => $"{Version}.{ticketId:N}";

    private string Signature(string payload) =>
        Base64Url.EncodeToString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload)));
}
