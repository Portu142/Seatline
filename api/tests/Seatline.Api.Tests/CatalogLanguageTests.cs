using System.Net.Http.Json;
using Microsoft.Extensions.Primitives;
using Seatline.Api.Catalog;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CatalogLanguageTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("es", "es")]
    [InlineData("es-ES,es;q=0.9,en;q=0.8", "es")]
    [InlineData("fr-FR,es;q=0.8,en;q=0.5", "es")]
    [InlineData("en-GB,es;q=0.9", "en")]
    [InlineData("es;q=0.4,en;q=0.9", "en")]
    [InlineData("es;q=0,en", "en")]
    [InlineData("fr, de", "en")]
    [InlineData("", "en")]
    public void Request_language_is_the_most_preferred_supported_one(string header, string expected) =>
        Assert.Equal(expected, RequestLanguage.Detect(new StringValues(header)));

    [Fact]
    public async Task Spanish_readers_get_the_spanish_title_and_synopsis_and_others_the_original()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var title = $"Glass movie {Guid.NewGuid():N}";
        var movie = await CreateAsync(admin, new MovieRequest(
            title, "A caretaker keeps a greenhouse alive.", 104, "12", null, "Película de cristal", "Un guarda cuida un invernadero."));
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());

        var spanish = await DetailAsync(screening.Id, "es-ES,es;q=0.9");
        var english = await DetailAsync(screening.Id, "en-GB");

        Assert.Equal("Película de cristal", spanish.MovieTitle);
        Assert.Equal("Un guarda cuida un invernadero.", spanish.Synopsis);
        Assert.Equal(title, english.MovieTitle);
        Assert.Equal("A caretaker keeps a greenhouse alive.", english.Synopsis);

        using var reader = factory.CreateClient();
        reader.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var list = (await reader.GetFromJsonAsync<ScreeningDto[]>(
            $"/api/screenings?from={Uri.EscapeDataString(screening.StartsAt.ToString("O"))}", Ct))!;
        Assert.Equal("Película de cristal", list.Single(s => s.Id == screening.Id).MovieTitle);
    }

    [Fact]
    public async Task A_movie_without_translation_shows_the_original_to_spanish_readers()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());

        var spanish = await DetailAsync(screening.Id, "es");

        Assert.Equal(movie.Title, spanish.MovieTitle);
        Assert.Equal(movie.Synopsis, spanish.Synopsis);
    }

    [Fact]
    public async Task The_catalog_keeps_both_languages_and_a_blank_translation_is_none()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var translated = await CreateAsync(admin, new MovieRequest(
            $"Both {Guid.NewGuid():N}", "Original.", 100, "TP", null, "  Ambas  ", "Traducida."));
        var blank = await CreateAsync(admin, new MovieRequest(
            $"Blank {Guid.NewGuid():N}", "Original.", 100, "TP", null, "   ", ""));

        Assert.Equal("Ambas", translated.TitleEs);
        Assert.Equal("Traducida.", translated.SynopsisEs);
        Assert.Null(blank.TitleEs);
        Assert.Null(blank.SynopsisEs);
        var listed = (await admin.GetFromJsonAsync<MovieDto>($"/api/movies/{translated.Id}", Ct))!;
        Assert.Equal(translated, listed);
    }

    private async Task<ScreeningDetailDto> DetailAsync(Guid screeningId, string acceptLanguage)
    {
        using var reader = factory.CreateClient();
        reader.DefaultRequestHeaders.AcceptLanguage.ParseAdd(acceptLanguage);
        return (await reader.GetFromJsonAsync<ScreeningDetailDto>($"/api/screenings/{screeningId}", Ct))!;
    }

    private static async Task<MovieDto> CreateAsync(HttpClient admin, MovieRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/movies", request, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
    }
}
