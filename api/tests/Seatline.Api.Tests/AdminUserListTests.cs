using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Users;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AdminUserListTests(SeatlineApiFactory factory)
{
    private const string Users = "/api/admin/users";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The database is shared: every test searches for a text only its own accounts carry.</summary>
    private static string NewMarker() => $"m{Guid.NewGuid():N}";

    /// <summary>Stores accounts with exactly these roles, none included; they cannot sign in.</summary>
    private Task<Guid> AddAsync(string displayName, params string[] roles) =>
        AddAsync(displayName, $"list-{Guid.NewGuid():N}@test.seatline.dev", roles);

    private Task<Guid> AddAsync(string displayName, string email, string[] roles) =>
        factory.WithDbAsync(async db =>
        {
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email = email,
                NormalizedEmail = email.ToUpperInvariant(),
                DisplayName = displayName,
                CreatedAt = DateTimeOffset.UtcNow,
                SecurityStamp = Guid.NewGuid().ToString(),
            };
            db.Users.Add(user);
            foreach (var roleId in await db.Roles.Where(r => roles.Contains(r.Name!)).Select(r => r.Id).ToListAsync(Ct))
            {
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = roleId });
            }

            await db.SaveChangesAsync(Ct);
            return user.Id;
        });

    /// <summary>A throwaway box office account, signed in.</summary>
    private async Task<HttpClient> NewAdminAsync()
    {
        var (_, email) = await TestUsers.CreateAsync(factory, Roles.Admin);
        return await factory.CreateClientAsAsync(email);
    }

    private static async Task<AdminUserPageDto> ListAsync(
        HttpClient client, string search, string? role = null, int? page = null)
    {
        var url = $"{Users}?search={Uri.EscapeDataString(search)}"
            + (role is null ? "" : $"&role={role}")
            + (page is null ? "" : $"&page={page}");
        return (await client.GetFromJsonAsync<AdminUserPageDto>(url, Ct))!;
    }

    private static IEnumerable<Guid> Ids(AdminUserPageDto page) => page.Users.Select(u => u.Id);

    [Fact]
    public async Task Lists_staff_first_then_by_name()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var customer = await AddAsync($"A {marker}", Roles.Customer);
        var validator = await AddAsync($"B {marker}", Roles.Validator);
        var boss = await AddAsync($"C {marker}", Roles.Admin);
        var secondCustomer = await AddAsync($"D {marker}", Roles.Customer);

        var page = await ListAsync(admin, marker);

        Assert.Equal([boss, validator, customer, secondCustomer], Ids(page));
        Assert.Equal(
            [Roles.Admin, Roles.Validator, Roles.Customer, Roles.Customer], page.Users.Select(u => u.Role));
        Assert.Equal((4, 1, 50), (page.Total, page.Page, page.PageSize));
    }

    [Fact]
    public async Task An_account_counts_as_its_highest_role()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var none = await AddAsync($"A {marker}");
        var door = await AddAsync($"B {marker}", Roles.Customer, Roles.Validator);
        var boss = await AddAsync($"C {marker}", Roles.Customer, Roles.Validator, Roles.Admin);

        var all = await ListAsync(admin, marker);

        Assert.Equal([boss, door, none], Ids(all));
        Assert.Equal([Roles.Admin, Roles.Validator, Roles.Customer], all.Users.Select(u => u.Role));
        Assert.Equal([boss], Ids(await ListAsync(admin, marker, Roles.Admin)));
        Assert.Equal([door], Ids(await ListAsync(admin, marker, Roles.Validator)));
        Assert.Equal([none], Ids(await ListAsync(admin, marker, Roles.Customer)));
    }

    [Fact]
    public async Task A_change_answers_with_the_highest_role()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var boss = await AddAsync($"A {marker}", Roles.Validator, Roles.Admin);
        var none = await AddAsync($"B {marker}");

        foreach (var (id, role) in new[] { (boss, Roles.Admin), (none, Roles.Customer) })
        {
            foreach (var action in new[] { "deactivate", "activate" })
            {
                var response = await admin.PostAsync($"{Users}/{id}/{action}", null, Ct);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(role, (await response.Content.ReadFromJsonAsync<AdminUserDto>(Ct))!.Role);
            }
        }
    }

    [Fact]
    public async Task Searches_name_and_email_ignoring_case_and_outer_spaces()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var byName = await AddAsync($"Ana {marker}", Roles.Customer);
        var byEmail = await AddAsync("Berta", $"{marker}@test.seatline.dev", [Roles.Customer]);

        var page = await ListAsync(admin, $"  {marker.ToUpperInvariant()}  ");

        Assert.Equal([byName, byEmail], Ids(page));
        Assert.Equal(2, page.Total);
    }

    [Theory]
    [InlineData("100%", "1000")]
    [InlineData("a_b", "axb")]
    [InlineData(@"c\d", "cd")]
    public async Task Percent_and_underscore_are_plain_characters(string text, string lookalike)
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var exact = await AddAsync($"{marker} {text}", Roles.Customer);
        await AddAsync($"{marker} {lookalike}", Roles.Customer);

        var page = await ListAsync(admin, $"{marker} {text}");

        Assert.Equal([exact], Ids(page));
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task Filters_by_role()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        await AddAsync($"A {marker}", Roles.Customer);
        var validator = await AddAsync($"B {marker}", Roles.Validator);
        await AddAsync($"C {marker}", Roles.Admin);

        var page = await ListAsync(admin, marker, Roles.Validator);

        Assert.Equal([validator], Ids(page));
        Assert.Equal(1, page.Total);
        var unknown = await admin.GetAsync($"{Users}?role=boss", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Pages_by_50()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        // One name for all, so only the id orders them.
        var ids = new List<Guid>();
        for (var i = 0; i < 51; i++)
        {
            ids.Add(await AddAsync($"Same {marker}", Roles.Customer));
        }

        var first = await ListAsync(admin, marker);
        var second = await ListAsync(admin, marker, page: 2);

        Assert.Equal((50, 51, 1), (first.Users.Count, first.Total, first.Page));
        Assert.Equal((1, 51, 2), (second.Users.Count, second.Total, second.Page));
        // PostgreSQL orders uuids as their text form sorts.
        Assert.Equal(ids.OrderBy(id => id.ToString(), StringComparer.Ordinal), Ids(first).Concat(Ids(second)));
        foreach (var past in new[] { 3, int.MaxValue })
        {
            var empty = await ListAsync(admin, marker, page: past);
            Assert.Empty(empty.Users);
            Assert.Equal((51, past), (empty.Total, empty.Page));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{Users}?page=0", Ct)).StatusCode);
    }

    [Fact]
    public async Task Marks_own_and_demo_accounts()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var marker = NewMarker();
        await AddAsync($"A {marker}", Roles.Customer);

        var demo = await ListAsync(admin, "@seatline.dev");
        var other = await ListAsync(admin, marker);

        string? LockOf(string email) => Assert.Single(demo.Users, u => u.Email == email).Locked;
        Assert.Equal("self", LockOf("admin@seatline.dev"));
        Assert.Equal("demo", LockOf("validator@seatline.dev"));
        Assert.Equal("demo", LockOf("customer@seatline.dev"));
        Assert.Null(Assert.Single(other.Users).Locked);
    }

    [Fact]
    public async Task Shows_state_and_last_access()
    {
        var admin = await NewAdminAsync();
        var marker = NewMarker();
        var fresh = await AddAsync($"A {marker}", Roles.Customer);
        var off = await AddAsync($"B {marker}", Roles.Customer);
        var at = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        await factory.WithDbAsync(db => db.Users.Where(u => u.Id == off).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.DeactivatedAt, at).SetProperty(u => u.LastSeenAt, at), Ct));

        var page = await ListAsync(admin, marker);

        Assert.Equal([fresh, off], Ids(page));
        Assert.Equal((true, (DateTimeOffset?)null), (page.Users[0].Active, page.Users[0].LastSeenAt));
        Assert.Equal((false, (DateTimeOffset?)at), (page.Users[1].Active, page.Users[1].LastSeenAt));
    }
}
