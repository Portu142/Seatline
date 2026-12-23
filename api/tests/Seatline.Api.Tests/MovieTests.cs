using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Catalog;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class MovieTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MovieRequest ValidRequest(string? title = null) =>
        new(title ?? $"Movie {Guid.NewGuid():N}", "A synopsis.", 120, "16", "https://example.com/poster.jpg");

    [Fact]
    public async Task Admin_can_create_update_and_delete_a_movie()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidRequest();

        var created = await admin.PostAsJsonAsync("/api/admin/movies", request, Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var movie = (await created.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
        Assert.Equal(request.Title, movie.Title);
        Assert.EndsWith($"/api/movies/{movie.Id}", created.Headers.Location!.ToString());

        var fetched = await admin.GetFromJsonAsync<MovieDto>($"/api/movies/{movie.Id}", Ct);
        Assert.Equal(movie, fetched);

        var newTitle = $"Renamed {Guid.NewGuid():N}";
        var updated = await admin.PutAsJsonAsync($"/api/admin/movies/{movie.Id}", request with { Title = newTitle }, Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(newTitle, (await updated.Content.ReadFromJsonAsync<MovieDto>(Ct))!.Title);

        var deleted = await admin.DeleteAsync($"/api/admin/movies/{movie.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var gone = await admin.GetAsync($"/api/movies/{movie.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/movies/{movie.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Movies_are_public_and_ordered_by_title()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        await CatalogApi.CreateMovieAsync(admin);
        using var anonymous = factory.CreateClient();

        var response = await anonymous.GetAsync("/api/movies", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var movies = (await response.Content.ReadFromJsonAsync<MovieDto[]>(Ct))!;
        Assert.NotEmpty(movies);
        Assert.Equal(movies.OrderBy(m => m.Title, StringComparer.Ordinal).Select(m => m.Id), movies.Select(m => m.Id));
    }

    public static TheoryData<string, string, int, string, string?> InvalidMovies => new()
    {
        { "empty title", "", 100, "12", null },
        { "long title", new string('x', 201), 100, "12", null },
        { "zero duration", "Valid title", 0, "12", null },
        { "too long duration", "Valid title", 401, "12", null },
        { "unknown rating", "Valid title", 100, "PG", null },
        { "http poster", "Valid title", 100, "12", "http://x.example/p.jpg" },
        { "not a url", "Valid title", 100, "12", "not-a-url" },
    };

    [Theory]
    [MemberData(nameof(InvalidMovies))]
    public async Task Invalid_movies_are_rejected(string scenario, string title, int duration, string rating, string? poster)
    {
        Assert.NotEmpty(scenario);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.PostAsJsonAsync(
            "/api/admin/movies", new MovieRequest(title, "A synopsis.", duration, rating, poster), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Only_admins_can_change_movies(string? email, HttpStatusCode expected)
    {
        using var client = email is null ? factory.CreateClient() : await factory.CreateClientAsAsync(email);

        var response = await client.PostAsJsonAsync("/api/admin/movies", ValidRequest(), Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Movie_with_screenings_cannot_be_deleted()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var start = factory.NextSlot();
        await factory.WithDbAsync(async db =>
        {
            db.Screenings.Add(new Screening
            {
                Id = Guid.NewGuid(),
                MovieId = movie.Id,
                AuditoriumId = HallLayout.AuditoriumId,
                StartsAt = start,
                EndsAt = start.AddMinutes(movie.DurationMinutes),
                Price = 9.5m,
                Status = ScreeningStatus.Cancelled,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });

        var response = await admin.DeleteAsync($"/api/admin/movies/{movie.Id}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Auditorium_layout_lists_200_seats()
    {
        using var anonymous = factory.CreateClient();

        var halls = (await anonymous.GetFromJsonAsync<AuditoriumDto[]>("/api/auditoriums", Ct))!;

        var hall = Assert.Single(halls);
        Assert.Equal(200, hall.Seats.Count);
        Assert.Equal((10, 21, 200, true), (hall.Lines, hall.Columns, hall.Capacity, hall.Active));
        Assert.Equal(
            HallLayout.Seats().Select(s => (s.Id, s.Line, s.Column)), hall.Seats.Select(s => (s.Id, s.Line, s.Column)));
        Assert.Equal(("A", 1), (hall.Seats[0].Row, hall.Seats[0].Number));
        Assert.Equal(("J", 20), (hall.Seats[^1].Row, hall.Seats[^1].Number));
        Assert.Equal("Standard", hall.Seats[0].Kind);
        Assert.Equal("Accessible", hall.Seats[^1].Kind);
    }
}
