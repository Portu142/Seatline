using Seatline.Api.Catalog;

namespace Seatline.Api.Tests;

public sealed class HallNameTests
{
    [Theory]
    [InlineData("sala 4", "Hall 4")]
    [InlineData("  SALA   4 ", "Hall 4")]
    [InlineData("Hall 04", "Hall 4")]
    [InlineData("hall 4", "Hall 4")]
    [InlineData("Sala 00", "Hall 0")]
    [InlineData(" Sala  Dorada ", "Sala Dorada")]
    [InlineData("Hall Dorada", "Hall Dorada")]
    [InlineData("Hall 4 bis", "Hall 4 bis")]
    [InlineData("Hall4", "Hall4")]
    public void Normalize_stores_numbered_names_one_way(string typed, string stored) =>
        Assert.Equal(stored, HallNames.Normalize(typed));

    [Theory]
    [InlineData("Sala Ámbar")]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467")] // a family, joined
    [InlineData("\u2764\uFE0F\u200D\U0001F525")] // a heart on fire: the joiner follows a variation selector
    [InlineData("\u0915\u094D\u200D\u0937")] // Devanagari, where the joiner follows a combining sign
    public void Check_accepts_what_can_be_seen(string name) => Assert.Null(HallNames.Check(HallNames.Normalize(name)));

    [Theory]
    [InlineData("\u200B")]
    [InlineData("Hall 2\u200B")]
    [InlineData("\uFEFFHall 2")]
    [InlineData("Ha\u00ADll 2")]
    [InlineData("\u202E2 llaH")]
    [InlineData("\u2066Hall 2\u2069")]
    [InlineData("Hall \U000E0032")] // a tag character, outside the basic plane
    [InlineData("\u200D")]
    [InlineData("\u200DHall 2")]
    [InlineData("Hall 2\u200D")]
    [InlineData("Hall\u200D 2")]
    [InlineData("Hall \u200D2")]
    [InlineData("a\u200D\u200Db")]
    public void Check_refuses_what_cannot_be_seen(string name) =>
        Assert.Equal("Name cannot contain invisible characters.", HallNames.Check(HallNames.Normalize(name)));

    [Fact]
    public void Half_a_character_is_refused_and_does_not_throw()
    {
        // Not in an attribute, which cannot carry it.
        foreach (var name in new[] { "Hall \uD800", "\uDC00 Hall", "\uDC00\uD800" })
        {
            Assert.Equal("Name contains invalid characters.", HallNames.Check(HallNames.Normalize(name)));
        }
    }

    [Theory]
    [InlineData("Hall 4", "Hall 4", "Sala 4")]
    [InlineData("Hall Dorada", "Hall Dorada", "Hall Dorada")]
    [InlineData("Hall 4 bis", "Hall 4 bis", "Hall 4 bis")]
    [InlineData("Sala Dorada", "Sala Dorada", "Sala Dorada")]
    public void Show_translates_only_numbered_names(string stored, string english, string spanish)
    {
        Assert.Equal(english, HallNames.Show(stored, spanish: false));
        Assert.Equal(spanish, HallNames.Show(stored, spanish: true));
    }

    [Fact]
    public void Natural_order_compares_numbers_as_numbers()
    {
        string[] names = ["Studio", "Hall 10", "hall 2b", "Hall 2", "Gold", "Hall 1", "Hall"];

        Assert.Equal(
            ["Gold", "Hall", "Hall 1", "Hall 2", "hall 2b", "Hall 10", "Studio"],
            names.Order(HallNames.NaturalOrder));
    }

    [Fact]
    public void Natural_order_takes_numbers_of_any_length()
    {
        var nines = "Hall " + new string('9', 5000);
        var next = "Hall 1" + new string('0', 5000);
        var paddedTwo = "Hall " + new string('0', 5000) + "2";

        Assert.Equal(
            ["Hall 1", paddedTwo, "Hall 3", nines, next],
            new[] { next, "Hall 3", nines, paddedTwo, "Hall 1" }.Order(HallNames.NaturalOrder));
    }
}
