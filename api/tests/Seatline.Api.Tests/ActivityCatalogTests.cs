using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Catalog;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ActivityCatalogTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<List<ActivityEntry>> EntriesAsync(Guid subjectId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == subjectId).OrderBy(e => e.At).ToListAsync(Ct));

    private Task<Guid> AdminIdAsync() =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Email == "admin@seatline.dev").Select(u => u.Id).SingleAsync(Ct));

    private Task<int> CountByLabelAsync(string label) =>
        factory.WithDbAsync(db => db.ActivityEntries.CountAsync(e => e.SubjectLabel == label, Ct));

    private static JsonElement[] Changes(ActivityEntry entry) =>
        JsonDocument.Parse(entry.Data).RootElement.GetProperty("changes").EnumerateArray().ToArray();

    private static JsonElement ChangeOf(JsonElement[] changes, string field) =>
        changes.Single(c => c.GetProperty("field").GetString() == field);

    private static MovieRequest ValidMovie(string? title = null) =>
        new(title ?? $"Activity {Guid.NewGuid():N}", "A synopsis.", 120, "16", "https://example.com/poster.jpg");

    private static async Task<MovieDto> CreateMovieAsync(HttpClient admin, MovieRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/movies", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
    }

    [Fact]
    public async Task Creating_a_movie_records_movie_created()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidMovie();

        var movie = await CreateMovieAsync(admin, request);

        var entry = Assert.Single(await EntriesAsync(movie.Id));
        Assert.Equal("movie.created", entry.Action);
        Assert.Equal("Daniel Ruiz", entry.ActorName);
        Assert.Equal(await AdminIdAsync(), entry.ActorId);
        Assert.Equal(request.Title, entry.SubjectLabel);
        Assert.Equal("{}", JsonDocument.Parse(entry.Data).RootElement.GetRawText());
    }

    [Fact]
    public async Task Updating_a_movie_records_only_changed_fields()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidMovie();
        var movie = await CreateMovieAsync(admin, request);

        var response = await admin.PutAsJsonAsync(
            $"/api/admin/movies/{movie.Id}",
            request with { Title = request.Title + " II", DurationMinutes = 130, Synopsis = "Another synopsis." },
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(await EntriesAsync(movie.Id), e => e.Action == "movie.updated");
        Assert.Equal(request.Title + " II", entry.SubjectLabel);
        var changes = Changes(entry);
        Assert.Equal(["durationMinutes", "synopsis", "title"], changes.Select(c => c.GetProperty("field").GetString()).Order(StringComparer.Ordinal));
        var title = ChangeOf(changes, "title");
        Assert.Equal(request.Title, title.GetProperty("before").GetString());
        Assert.Equal(request.Title + " II", title.GetProperty("after").GetString());
        var duration = ChangeOf(changes, "durationMinutes");
        Assert.Equal(120, duration.GetProperty("before").GetInt32());
        Assert.Equal(130, duration.GetProperty("after").GetInt32());
        var synopsis = ChangeOf(changes, "synopsis");
        Assert.Equal(JsonValueKind.Null, synopsis.GetProperty("before").ValueKind);
        Assert.Equal(JsonValueKind.Null, synopsis.GetProperty("after").ValueKind);
    }

    [Fact]
    public async Task Saving_a_movie_unchanged_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidMovie();
        var movie = await CreateMovieAsync(admin, request);

        var response = await admin.PutAsJsonAsync($"/api/admin/movies/{movie.Id}", request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(await EntriesAsync(movie.Id), e => e.Action == "movie.updated");
    }

    [Fact]
    public async Task Deleting_a_movie_records_movie_deleted()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidMovie();
        var movie = await CreateMovieAsync(admin, request);

        var response = await admin.DeleteAsync($"/api/admin/movies/{movie.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var entry = Assert.Single(await EntriesAsync(movie.Id), e => e.Action == "movie.deleted");
        Assert.Equal(request.Title, entry.SubjectLabel);
        Assert.Equal("Daniel Ruiz", entry.ActorName);
    }

    [Fact]
    public async Task Refused_movie_create_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var title = $"Refused {Guid.NewGuid():N}";

        var response = await admin.PostAsJsonAsync("/api/admin/movies", ValidMovie(title) with { DurationMinutes = 0 }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountByLabelAsync(title));
    }

    private static TicketTypeRequest ValidTariff(string? name = null) =>
        new(name ?? "Act " + Guid.NewGuid().ToString("N")[..8], "Actividad", 20, true, 40);

    private static async Task<AdminTicketTypeDto> CreateTariffAsync(HttpClient admin, TicketTypeRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/ticket-types", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;
    }

    [Fact]
    public async Task Tariff_actions_are_recorded()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidTariff();
        var tariff = await CreateTariffAsync(admin, request);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(
            $"/api/admin/ticket-types/{tariff.Id}", request with { DiscountPercent = 35 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ticket-types/{tariff.Id}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ticket-types/{tariff.Id}/activate", null, Ct)).StatusCode);

        var entries = await EntriesAsync(tariff.Id);
        Assert.Equal(
            ["tariff.created", "tariff.updated", "tariff.deactivated", "tariff.activated"],
            entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(request.Name, e.SubjectLabel));
        var change = Assert.Single(Changes(entries[1]));
        Assert.Equal("discountPercent", change.GetProperty("field").GetString());
        Assert.Equal(20, change.GetProperty("before").GetInt32());
        Assert.Equal(35, change.GetProperty("after").GetInt32());
    }

    [Fact]
    public async Task Saving_a_tariff_unchanged_or_repeating_its_state_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidTariff();
        var tariff = await CreateTariffAsync(admin, request);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/admin/ticket-types/{tariff.Id}", request, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/ticket-types/{tariff.Id}/activate", null, Ct)).StatusCode);

        Assert.Equal(["tariff.created"], (await EntriesAsync(tariff.Id)).Select(e => e.Action));
    }

    [Fact]
    public async Task Refused_tariff_create_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var name = "Refused " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/admin/ticket-types", ValidTariff(name) with { DiscountPercent = 95 }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountByLabelAsync(name));
    }

    [Fact]
    public async Task Hall_actions_are_recorded_under_the_halls_category()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var response = await admin.PostAsJsonAsync("/api/admin/auditoriums", new SaveHallRequest("sala 601", ["SSS"]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var hall = (await response.Content.ReadFromJsonAsync<HallDto>(Ct))!;
        var url = $"/api/admin/auditoriums/{hall.Id}";
        await admin.PutAsJsonAsync(url, new SaveHallRequest("Sala Verde", ["SS"]), Ct);
        await admin.PostAsync($"{url}/deactivate", null, Ct);
        await admin.PostAsync($"{url}/activate", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(url, Ct)).StatusCode);

        var entries = await EntriesAsync(hall.Id);
        Assert.Equal(
            [
                "hall.activated Sala Verde", "hall.created Hall 601", "hall.deactivated Sala Verde",
                "hall.deleted Sala Verde", "hall.updated Sala Verde",
            ],
            entries.Select(e => $"{e.Action} {e.SubjectLabel}").Order(StringComparer.Ordinal));

        var (from, to) = (entries[0].At.AddDays(-1), entries[^1].At.AddDays(1));
        var page = (await admin.GetFromJsonAsync<ActivityPageDto>(
            $"/api/admin/activity?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&category=halls", Ct))!;
        Assert.All(page.Entries, e => Assert.StartsWith("hall.", e.Action));
        Assert.Equal(5, page.Entries.Count(e => e.SubjectId == hall.Id));
    }

    private static CouponRequest ValidCoupon(string? code = null) =>
        new(code ?? "A" + Guid.NewGuid().ToString("N")[..10], "Percent", 15, 10, null);

    private static async Task<AdminCouponDto> CreateCouponAsync(HttpClient admin, CouponRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/coupons", request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminCouponDto>(Ct))!;
    }

    [Fact]
    public async Task Coupon_actions_are_recorded_with_the_upper_case_code()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidCoupon();
        var coupon = await CreateCouponAsync(admin, request);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(
            $"/api/admin/coupons/{coupon.Id}", request with { Value = 20, MaxUses = 25 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/activate", null, Ct)).StatusCode);

        var entries = await EntriesAsync(coupon.Id);
        Assert.Equal(
            ["coupon.created", "coupon.updated", "coupon.deactivated", "coupon.activated"],
            entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(request.Code.ToUpperInvariant(), e.SubjectLabel));
        var changes = Changes(entries[1]);
        Assert.Equal(["maxUses", "value"], changes.Select(c => c.GetProperty("field").GetString()).Order(StringComparer.Ordinal));
        var value = ChangeOf(changes, "value");
        Assert.Equal(15m, value.GetProperty("before").GetDecimal());
        Assert.Equal(20m, value.GetProperty("after").GetDecimal());
    }

    [Fact]
    public async Task Saving_a_coupon_unchanged_or_repeating_its_state_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidCoupon();
        var coupon = await CreateCouponAsync(admin, request);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/admin/coupons/{coupon.Id}", request, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/coupons/{coupon.Id}/activate", null, Ct)).StatusCode);

        Assert.Equal(["coupon.created"], (await EntriesAsync(coupon.Id)).Select(e => e.Action));
    }

    [Fact]
    public async Task Refused_coupon_create_records_nothing()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidCoupon();

        var response = await admin.PostAsJsonAsync("/api/admin/coupons", request with { Value = 95 }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountByLabelAsync(request.Code.ToUpperInvariant()));
    }
}
