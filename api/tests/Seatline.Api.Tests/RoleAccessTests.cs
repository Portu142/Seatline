using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Door;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class RoleAccessTests(SeatlineApiFactory factory)
{
    private const string AdminArea = "/api/admin/screenings";
    private const string DoorArea = "/api/door/validate";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A door request for a screening that does not exist: 404 once past authorization.</summary>
    private static Task<HttpResponseMessage> PostDoorAsync(HttpClient client) =>
        client.PostAsJsonAsync(DoorArea, new ValidateTicketRequest(Guid.NewGuid(), "SL1.x.y"), Ct);

    [Theory]
    [InlineData("customer@seatline.dev", Roles.Customer)]
    [InlineData("admin@seatline.dev", Roles.Admin)]
    [InlineData("validator@seatline.dev", Roles.Validator)]
    public async Task Demo_users_are_seeded_with_their_role(string email, string role)
    {
        var auth = await factory.LoginAsync(email);

        Assert.Equal([role], auth.User.Roles);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.OK)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Admin_area_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.GetAsync(AdminArea, Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("validator@seatline.dev", HttpStatusCode.NotFound)]
    [InlineData("admin@seatline.dev", HttpStatusCode.NotFound)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Door_area_is_for_validators_and_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await PostDoorAsync(client);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.NotFound)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Box_office_order_cancel_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.PostAsync($"/api/admin/orders/{Guid.NewGuid()}/cancel", null, Ct);

        Assert.Equal(expected, response.StatusCode); // an admin gets past authorization: no such order
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.BadRequest)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Screening_edit_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.PutAsJsonAsync(
            $"{AdminArea}/{Guid.NewGuid()}", new UpdateScreeningRequest(Guid.NewGuid(), factory.NextSlot(), 8.50m), Ct);

        Assert.Equal(expected, response.StatusCode); // an admin gets past authorization: no such film
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.OK)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Box_office_order_search_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.GetAsync("/api/admin/orders?email=nobody@test.seatline.dev", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.OK)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task Activity_log_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.GetAsync("/api/admin/activity?from=2001-01-01&to=2001-01-02", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.OK, HttpStatusCode.NotFound)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    public async Task Failed_emails_are_only_for_admins(string email, HttpStatusCode lists, HttpStatusCode byId)
    {
        using var client = await factory.CreateClientAsAsync(email);
        var id = Guid.NewGuid();

        Assert.Equal(lists, (await client.GetAsync("/api/admin/emails", Ct)).StatusCode);
        Assert.Equal(lists, (await client.GetAsync("/api/admin/emails/count", Ct)).StatusCode);
        Assert.Equal(byId, (await client.GetAsync($"/api/admin/emails/{id}", Ct)).StatusCode);
        Assert.Equal(byId, (await client.PostAsync($"/api/admin/emails/{id}/retry", null, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.BadRequest, HttpStatusCode.NotFound)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    public async Task Staff_changes_are_only_for_admins(string email, HttpStatusCode create, HttpStatusCode byId)
    {
        using var client = await factory.CreateClientAsAsync(email);
        var user = $"/api/admin/users/{Guid.NewGuid()}";

        Assert.Equal(create, (await client.PostAsJsonAsync("/api/admin/users", new { }, Ct)).StatusCode);
        Assert.Equal(byId, (await client.PutAsJsonAsync($"{user}/role", new { role = Roles.Admin }, Ct)).StatusCode);
        Assert.Equal(byId, (await client.PostAsync($"{user}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(byId, (await client.PostAsync($"{user}/activate", null, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("admin@seatline.dev", HttpStatusCode.OK)]
    [InlineData("customer@seatline.dev", HttpStatusCode.Forbidden)]
    [InlineData("validator@seatline.dev", HttpStatusCode.Forbidden)]
    public async Task User_list_is_only_for_admins(string email, HttpStatusCode expected)
    {
        using var client = await factory.CreateClientAsAsync(email);

        var response = await client.GetAsync("/api/admin/users", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Protected_areas_require_a_token()
    {
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(AdminArea, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostDoorAsync(client)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PutAsJsonAsync(
                $"{AdminArea}/{Guid.NewGuid()}", new UpdateScreeningRequest(Guid.NewGuid(), factory.NextSlot(), 8.50m), Ct))
            .StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/orders?email=a@b.c", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/admin/activity?from=2001-01-01&to=2001-01-02", Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PostAsync($"/api/admin/orders/{Guid.NewGuid()}/cancel", null, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/users", Ct)).StatusCode);
        var user = $"/api/admin/users/{Guid.NewGuid()}";
        Assert.Equal(
            HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/admin/users", new { }, Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.PutAsJsonAsync($"{user}/role", new { role = Roles.Admin }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"{user}/deactivate", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"{user}/activate", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Placeholder_role_check_endpoints_are_gone()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/door/status", Ct)).StatusCode);
    }

    [Fact]
    public async Task Newly_registered_users_cannot_reach_the_admin_area()
    {
        using var client = factory.CreateClient();
        var register = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest($"sneaky-{Guid.NewGuid():N}@example.com", "Password123", "Sneaky"),
            Ct);
        var auth = (await register.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", auth.AccessToken);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(AdminArea, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostDoorAsync(client)).StatusCode);
    }
}
