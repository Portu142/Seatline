using System.Net.Http.Json;
using Seatline.Api.Catalog;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Helpers that create catalog data through the public API.</summary>
public static class CatalogApi
{
    public static async Task<MovieDto> CreateMovieAsync(HttpClient admin, int durationMinutes = 100)
    {
        var response = await admin.PostAsJsonAsync(
            "/api/admin/movies",
            new MovieRequest($"Test movie {Guid.NewGuid():N}", "A synopsis.", durationMinutes, "12", null),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<MovieDto>(TestContext.Current.CancellationToken))!;
    }

    public static async Task<ScreeningDto> CreateScreeningAsync(
        HttpClient admin, Guid movieId, DateTimeOffset startsAt, decimal price = 8.50m)
    {
        var response = await admin.PostAsJsonAsync(
            "/api/admin/screenings",
            new CreateScreeningRequest(movieId, HallLayout.AuditoriumId, startsAt, price),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ScreeningDto>(TestContext.Current.CancellationToken))!;
    }
}
