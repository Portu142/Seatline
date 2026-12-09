using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Catalog;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ScreeningTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateScreeningRequest Request(Guid movieId, DateTimeOffset startsAt, decimal price = 8.50m) =>
        new(movieId, HallLayout.AuditoriumId, startsAt, price);

    [Fact]
    public async Task Admin_creates_a_screening_and_end_time_includes_cleaning()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin, 100);
        var start = factory.NextSlot();

        var response = await admin.PostAsJsonAsync("/api/admin/screenings", Request(movie.Id, start), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var screening = (await response.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!;
        Assert.EndsWith($"/api/screenings/{screening.Id}", response.Headers.Location!.ToString());
        Assert.Equal(start, screening.StartsAt);
        Assert.Equal(start.AddMinutes(115), screening.EndsAt);
        Assert.Equal(movie.Title, screening.MovieTitle);
        Assert.Equal("Scheduled", screening.Status);
        Assert.Equal(8.50m, screening.Price);
    }

    [Theory]
    [InlineData(2048, 3, 4, 10, 0, true)] // Wednesday at noon in Madrid
    [InlineData(2048, 3, 5, 10, 0, false)] // Thursday
    [InlineData(2048, 3, 3, 23, 30, true)] // Tuesday 23:30 UTC is already Wednesday 00:30 in Madrid
    [InlineData(2048, 3, 4, 23, 30, false)] // Wednesday 23:30 UTC is already Thursday in Madrid
    public async Task Screening_reads_say_whether_the_day_is_a_spectator_day_in_cinema_time(
        int year, int month, int day, int hour, int minute, bool expected)
    {
        var startsAt = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);
        Assert.Equal(DayOfWeek.Wednesday, new DateOnly(2048, 3, 4).DayOfWeek);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, startsAt);
        using var anonymous = factory.CreateClient();

        var detail = (await anonymous.GetFromJsonAsync<ScreeningDetailDto>($"/api/screenings/{screening.Id}", Ct))!;
        var list = (await anonymous.GetFromJsonAsync<List<ScreeningDto>>(
            $"/api/screenings?from={Uri.EscapeDataString(startsAt.AddMinutes(-1).ToString("O"))}&to={Uri.EscapeDataString(startsAt.AddMinutes(1).ToString("O"))}",
            Ct))!;

        Assert.Equal(expected, detail.IsSpectatorDay);
        Assert.Equal(expected, Assert.Single(list, s => s.Id == screening.Id).IsSpectatorDay);
        Assert.Equal(8.50m, detail.Price);
    }

    [Fact]
    public async Task Screening_detail_includes_the_film_details()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var created = await admin.PostAsJsonAsync(
            "/api/admin/movies",
            new MovieRequest($"Detail movie {Guid.NewGuid():N}", "A caretaker keeps a greenhouse alive.", 104, "16",
                "/posters/glass-orchard.svg"),
            Ct);
        var movie = (await created.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        using var anonymous = factory.CreateClient();

        var detail = (await anonymous.GetFromJsonAsync<ScreeningDetailDto>($"/api/screenings/{screening.Id}", Ct))!;

        Assert.Equal(screening.Id, detail.Id);
        Assert.Equal(movie.Title, detail.MovieTitle);
        Assert.Equal("A caretaker keeps a greenhouse alive.", detail.Synopsis);
        Assert.Equal(104, detail.DurationMinutes);
        Assert.Equal("16", detail.AgeRating);
        Assert.Equal("/posters/glass-orchard.svg", detail.PosterUrl);
    }

    [Fact]
    public async Task Overlapping_screening_is_rejected_with_409()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var first = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());

        var response = await admin.PostAsJsonAsync(
            "/api/admin/screenings", Request(movie.Id, first.EndsAt.AddMinutes(-1)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Hall 1 is busy from", body);
        Assert.Contains(movie.Title, body);
    }

    [Fact]
    public async Task Back_to_back_screening_is_allowed()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var first = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());

        var response = await admin.PostAsJsonAsync("/api/admin/screenings", Request(movie.Id, first.EndsAt), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Cancelling_frees_the_slot()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        using var anonymous = factory.CreateClient();
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var start = factory.NextSlot();
        var first = await CatalogApi.CreateScreeningAsync(admin, movie.Id, start);

        var cancel = await admin.PostAsync($"/api/admin/screenings/{first.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal("Cancelled", (await cancel.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!.Status);

        var again = await admin.PostAsJsonAsync("/api/admin/screenings", Request(movie.Id, start), Ct);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        var recreated = (await again.Content.ReadFromJsonAsync<ScreeningDto>(Ct))!;

        var from = Uri.EscapeDataString(start.AddMinutes(-1).ToString("O"));
        var to = Uri.EscapeDataString(start.AddHours(5).ToString("O"));
        var listed = (await anonymous.GetFromJsonAsync<ScreeningDto[]>($"/api/screenings?from={from}&to={to}", Ct))!;
        Assert.DoesNotContain(listed, s => s.Id == first.Id);
        Assert.Contains(listed, s => s.Id == recreated.Id);
    }

    public static TheoryData<string, int, decimal, bool> InvalidScreenings => new()
    {
        { "past start", 0, 8.50m, true },
        { "price too low", 1, 0.49m, true },
        { "price too high", 1, 50.01m, true },
        { "unknown movie", 1, 8.50m, false },
    };

    [Theory]
    [MemberData(nameof(InvalidScreenings))]
    public async Task Invalid_screenings_are_rejected(string scenario, int future, decimal price, bool knownMovie)
    {
        Assert.NotEmpty(scenario);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movieId = knownMovie ? (await CatalogApi.CreateMovieAsync(admin)).Id : Guid.NewGuid();
        var start = future == 0 ? DateTimeOffset.UtcNow.AddDays(-1) : factory.NextSlot();

        var response = await admin.PostAsJsonAsync("/api/admin/screenings", Request(movieId, start, price), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Concurrent_overlapping_creations_create_exactly_one()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var start = factory.NextSlot();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            await barrier.Task;
            return await admin.PostAsJsonAsync("/api/admin/screenings", Request(movie.Id, start), Ct);
        }).ToList();
        barrier.SetResult();
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Admin_list_by_day_includes_cancelled_with_counts()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        await admin.PostAsync($"/api/admin/screenings/{screening.Id}/cancel", null, Ct);
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var day = TimeZoneInfo.ConvertTime(screening.StartsAt, madrid).ToString("yyyy-MM-dd");

        var listed = (await admin.GetFromJsonAsync<AdminScreeningDto[]>($"/api/admin/screenings?date={day}", Ct))!;

        var row = Assert.Single(listed, s => s.Id == screening.Id);
        Assert.Equal("Cancelled", row.Status);
        Assert.Equal(0, row.HeldSeats);
        Assert.Equal(0, row.SoldSeats);
    }

    [Fact]
    public async Task Only_admins_can_create_screenings()
    {
        using var customer = await factory.CreateClientAsAsync("customer@seatline.dev");

        var response = await customer.PostAsJsonAsync(
            "/api/admin/screenings", Request(Guid.NewGuid(), factory.NextSlot()), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
