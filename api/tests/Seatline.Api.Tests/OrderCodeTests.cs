using Seatline.Api.Payments;

namespace Seatline.Api.Tests;

public sealed class OrderCodeTests
{
    [Fact]
    public void For_is_the_last_eight_hex_digits_in_upper_case()
    {
        Assert.Equal("0A1B2C3D", OrderCode.For(Guid.Parse("0193b1c2-0000-7000-8000-00000a1b2c3d")));
    }

    [Theory]
    [InlineData(" 0a1b2c3d ", "0A1B2C3D")]
    [InlineData("0A1B2C3D", "0A1B2C3D")]
    [InlineData("\t00ff00ff\n", "00FF00FF")]
    public void TryNormalize_accepts_eight_hex_digits_in_any_case(string input, string expected)
    {
        Assert.True(OrderCode.TryNormalize(input, out var code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData("0A1B2C3")]
    [InlineData("0A1B2C3D4")]
    [InlineData("ZZZZZZZZ")]
    [InlineData("0A1B 2C3")]
    [InlineData("")]
    [InlineData(null)]
    public void TryNormalize_refuses_anything_else(string? input)
    {
        Assert.False(OrderCode.TryNormalize(input, out var code));
        Assert.Equal("", code);
    }
}
