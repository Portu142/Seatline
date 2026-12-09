using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class TicketTypeTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TicketTypeRequest ValidRequest(string? name = null) =>
        new(name ?? $"Type {Guid.NewGuid():N}"[..20], "Tipo", 40, true, 5);

    private async Task<TicketTypeDto[]> PublicListAsync(string? acceptLanguage = null)
    {
        using var reader = factory.CreateClient();
        if (acceptLanguage is not null)
        {
            reader.DefaultRequestHeaders.AcceptLanguage.ParseAdd(acceptLanguage);
        }

        return (await reader.GetFromJsonAsync<TicketTypeDto[]>("/api/ticket-types", Ct))!;
    }

    [Fact]
    public async Task Admin_can_create_edit_and_deactivate_a_type()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var request = ValidRequest();

        var created = await admin.PostAsJsonAsync("/api/admin/ticket-types", request with { Name = "  " + request.Name + " " }, Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var type = (await created.Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;
        Assert.Equal(request.Name, type.Name);
        Assert.Equal(40, type.DiscountPercent);
        Assert.True(type.RequiresProof);
        Assert.False(type.IsDefault);
        Assert.True(type.Active);

        var edited = request with { Name = $"Edited {Guid.NewGuid():N}"[..20], DiscountPercent = 50, RequiresProof = false, SortOrder = 9 };
        var updated = await admin.PutAsJsonAsync($"/api/admin/ticket-types/{type.Id}", edited, Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = (await updated.Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;
        Assert.Equal(edited.Name, after.Name);
        Assert.Equal(50, after.DiscountPercent);
        Assert.False(after.RequiresProof);
        Assert.Equal(9, after.SortOrder);

        var deactivated = await admin.PostAsync($"/api/admin/ticket-types/{type.Id}/deactivate", null, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        Assert.False((await deactivated.Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!.Active);

        var all = (await admin.GetFromJsonAsync<AdminTicketTypeDto[]>("/api/admin/ticket-types", Ct))!;
        Assert.False(all.Single(t => t.Id == type.Id).Active);
        Assert.Contains(all, t => t.Id == DefaultTicketTypes.GeneralId);
    }

    [Fact]
    public async Task Deactivated_types_leave_the_public_list_and_return_when_activated()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var type = (await (await admin.PostAsJsonAsync("/api/admin/ticket-types", ValidRequest(), Ct))
            .Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;
        Assert.Contains(await PublicListAsync(), t => t.Id == type.Id);

        await admin.PostAsync($"/api/admin/ticket-types/{type.Id}/deactivate", null, Ct);
        Assert.DoesNotContain(await PublicListAsync(), t => t.Id == type.Id);

        var activated = await admin.PostAsync($"/api/admin/ticket-types/{type.Id}/activate", null, Ct);
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        Assert.Contains(await PublicListAsync(), t => t.Id == type.Id);
    }

    [Fact]
    public async Task Public_list_is_sorted_and_names_follow_the_request_language()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var name = $"Senior {Guid.NewGuid():N}"[..20];
        var type = (await (await admin.PostAsJsonAsync(
                "/api/admin/ticket-types", new TicketTypeRequest(name, "Mayor", 30, true, 3), Ct))
            .Content.ReadFromJsonAsync<AdminTicketTypeDto>(Ct))!;

        var english = await PublicListAsync("en-GB");
        var spanish = await PublicListAsync("es-ES,es;q=0.9");

        Assert.Equal(name, english.Single(t => t.Id == type.Id).Name);
        Assert.Equal("Mayor", spanish.Single(t => t.Id == type.Id).Name);
        Assert.Equal("General", english.Single(t => t.Id == DefaultTicketTypes.GeneralId).Name);
        Assert.Equal("Reducida", spanish.Single(t => t.Id == DefaultTicketTypes.ReducedId).Name);
        Assert.True(english.Single(t => t.Id == DefaultTicketTypes.GeneralId).IsDefault);
        var ids = english.Select(t => t.Id).ToList();
        Assert.True(ids.IndexOf(DefaultTicketTypes.GeneralId) < ids.IndexOf(DefaultTicketTypes.ReducedId));
        Assert.True(ids.IndexOf(DefaultTicketTypes.ReducedId) < ids.IndexOf(type.Id));
    }

    [Fact]
    public async Task Default_type_cannot_be_deactivated_or_discounted()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var deactivate = await admin.PostAsync(
            $"/api/admin/ticket-types/{DefaultTicketTypes.GeneralId}/deactivate", null, Ct);
        var discount = await admin.PutAsJsonAsync(
            $"/api/admin/ticket-types/{DefaultTicketTypes.GeneralId}",
            new TicketTypeRequest("General", "General", 10, false, 0), Ct);

        Assert.Equal(HttpStatusCode.Conflict, deactivate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, discount.StatusCode);
        Assert.Contains("Default ticket type is fixed.", await deactivate.Content.ReadAsStringAsync(Ct));
        var general = (await admin.GetFromJsonAsync<AdminTicketTypeDto[]>("/api/admin/ticket-types", Ct))!
            .Single(t => t.Id == DefaultTicketTypes.GeneralId);
        Assert.True(general.Active);
        Assert.Equal(0, general.DiscountPercent);
    }

    [Fact]
    public async Task Default_type_can_still_be_renamed_with_no_discount()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        var response = await admin.PutAsJsonAsync(
            $"/api/admin/ticket-types/{DefaultTicketTypes.GeneralId}",
            new TicketTypeRequest("General", "General", 0, false, 0), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_type_is_not_found()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/admin/ticket-types/{id}", ValidRequest(), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/ticket-types/{id}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/ticket-types/{id}/activate", null, Ct)).StatusCode);
    }

    public static TheoryData<string, string, string, int, int> InvalidTypes => new()
    {
        { "long name", "x41", new string('x', 41), 10, 0 },
        { "empty name", "empty", "", 10, 0 },
        { "blank name", "blank", "   ", 10, 0 },
        { "long spanish name", "es41", "Valid", 10, 0 },
        { "discount over 90", "d91", "Valid", 91, 0 },
        { "negative discount", "dneg", "Valid", -1, 0 },
        { "negative sort", "sneg", "Valid", 10, -1 },
    };

    [Theory]
    [MemberData(nameof(InvalidTypes))]
    public async Task Invalid_types_are_rejected(string scenario, string key, string name, int discount, int sort)
    {
        Assert.NotEmpty(scenario);
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var nameEs = key == "es41" ? new string('y', 41) : "Valido";

        var response = await admin.PostAsJsonAsync(
            "/api/admin/ticket-types", new TicketTypeRequest(name, nameEs, discount, false, sort), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Only_admins_manage_types(string? email, HttpStatusCode expected)
    {
        using var client = email is null ? factory.CreateClient() : await factory.CreateClientAsAsync(email);

        Assert.Equal(expected, (await client.GetAsync("/api/admin/ticket-types", Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsJsonAsync("/api/admin/ticket-types", ValidRequest(), Ct)).StatusCode);
        Assert.Equal(expected, (await client.PostAsync($"/api/admin/ticket-types/{DefaultTicketTypes.ReducedId}/deactivate", null, Ct)).StatusCode);
    }
}
