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
