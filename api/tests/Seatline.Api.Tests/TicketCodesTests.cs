using Microsoft.Extensions.Options;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

public sealed class TicketCodesTests
{
    private const string Key = "ticket-codes-tests-signing-key-0123456789";

    private static readonly Guid TicketId = Guid.Parse("01938a4e-7c2b-7d4f-9a1e-3b5c6d7e8f90");

    private static TicketCodes Codes(string key = Key) =>
        new(Options.Create(new TicketOptions { SigningKey = key }));

    [Fact]
    public void Created_code_verifies_to_its_ticket()
    {
        var codes = Codes();

        var code = codes.Create(TicketId);

        Assert.StartsWith($"SL1.{TicketId:N}.", code, StringComparison.Ordinal);
        var signature = code.Split('.')[2];
        Assert.Equal(43, signature.Length); // 32 bytes, base64url without padding
        Assert.DoesNotContain('=', signature);
        Assert.DoesNotContain('+', signature);
        Assert.DoesNotContain('/', signature);
        Assert.True(codes.TryVerify(code, out var verified));
        Assert.Equal(TicketId, verified);
        Assert.Equal(code, codes.Create(TicketId)); // deterministic
    }

    [Theory]
    [InlineData("id-char")]
    [InlineData("signature-char")]
    [InlineData("version")]
    [InlineData("lowercase-version")]
    [InlineData("no-signature")]
    [InlineData("empty-signature")]
    [InlineData("only-version")]
    [InlineData("extra-part")]
    [InlineData("padded-signature")]
    [InlineData("dashed-id")]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("garbage")]
    [InlineData("whitespace")]
    public void Tampered_codes_do_not_verify(string tampering)
    {
        var codes = Codes();
        var code = codes.Create(TicketId);
        var parts = code.Split('.');
        var tampered = tampering switch
        {
            "id-char" => $"SL1.{Flip(parts[1])}.{parts[2]}",
            "signature-char" => $"SL1.{parts[1]}.{Flip(parts[2])}",
            "version" => $"SL2.{parts[1]}.{parts[2]}",
            "lowercase-version" => $"sl1.{parts[1]}.{parts[2]}",
            "no-signature" => $"SL1.{parts[1]}",
            "empty-signature" => $"SL1.{parts[1]}.",
            "only-version" => "SL1.",
            "extra-part" => $"{code}.x",
            "padded-signature" => $"{code}=",
            "dashed-id" => $"SL1.{TicketId:D}.{parts[2]}",
            "empty" => "",
            "null" => null,
            "garbage" => "not a ticket code at all",
            "whitespace" => $" {code} ",
            _ => throw new ArgumentOutOfRangeException(nameof(tampering)),
        };

        Assert.False(codes.TryVerify(tampered, out var ticketId));
        Assert.Equal(Guid.Empty, ticketId);
    }

    [Fact]
    public void Id_of_one_ticket_with_the_signature_of_another_does_not_verify()
    {
        var codes = Codes();
        var other = Guid.Parse("01938a4e-7c2b-7d4f-9a1e-000000000001");
        var mine = codes.Create(TicketId).Split('.');
        var theirs = codes.Create(other).Split('.');

        Assert.False(codes.TryVerify($"SL1.{mine[1]}.{theirs[2]}", out _));
        Assert.False(codes.TryVerify($"SL1.{theirs[1]}.{mine[2]}", out _));
    }

    [Fact]
    public void A_code_signed_with_another_key_does_not_verify()
    {
        var code = Codes("another-signing-key-of-sufficient-length-987654").Create(TicketId);

        Assert.False(Codes().TryVerify(code, out _));
    }

    /// <summary>Changes the first character to a different one of the same alphabet.</summary>
    private static string Flip(string part) => (part[0] == 'a' ? 'b' : 'a') + part[1..];
}
