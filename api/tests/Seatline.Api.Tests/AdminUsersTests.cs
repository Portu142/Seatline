using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Door;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Users;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AdminUsersTests(SeatlineApiFactory factory)
{
    private const string Users = "/api/admin/users";
    private const string Password = SeatlineApiFactory.DemoPassword;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"staff-{Guid.NewGuid():N}@test.seatline.dev";

    private static CreateStaffRequest NewStaff(string role = Roles.Validator, string? email = null) =>
        new(email ?? NewEmail(), Password, "New Starter", role);

    private Task<(Guid UserId, string Email)> NewUserAsync(string role = Roles.Customer) =>
        TestUsers.CreateAsync(factory, role);

    /// <summary>A throwaway box office account, signed in.</summary>
    private async Task<(Guid Id, HttpClient Client)> NewAdminAsync()
    {
        var (id, email) = await NewUserAsync(Roles.Admin);
        return (id, await factory.CreateClientAsAsync(email));
    }

    private HttpClient ClientWith(string accessToken)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private static Task<HttpResponseMessage> PutRoleAsync(HttpClient client, Guid id, string role) =>
        client.PutAsJsonAsync($"{Users}/{id}/role", new ChangeRoleRequest(role), Ct);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid id, string action) =>
        client.PostAsync($"{Users}/{id}/{action}", null, Ct);

    private static async Task<AdminUserDto> ReadAsync(
        HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AdminUserDto>(Ct))!;
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        return problem.Extensions["reason"]?.ToString();
    }

    private async Task<HttpStatusCode> SignInStatusAsync(string email)
    {
        using var client = factory.CreateClient();
        return (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password), Ct)).StatusCode;
    }

    private Task<List<string>> RolesAsync(Guid userId) =>
        factory.WithDbAsync(db => db.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name!)
            .ToListAsync(Ct));

    private Task<AppUser> StoredUserAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, Ct));

    private Task<Guid> IdOfAsync(string email) =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));

    private Task<List<ActivityEntry>> EntriesAsync(Guid subjectId) =>
        factory.WithDbAsync(db => db.ActivityEntries.AsNoTracking()
            .Where(e => e.SubjectId == subjectId).OrderBy(e => e.At).ToListAsync(Ct));

    [Fact]
    public async Task Creates_door_staff_who_can_sign_in_and_validate()
    {
        var (_, admin) = await NewAdminAsync();
        var email = NewEmail();

        var response = await admin.PostAsJsonAsync(
            Users, new CreateStaffRequest(email, Password, "  Ana García ", Roles.Validator), Ct);
        var created = await ReadAsync(response, HttpStatusCode.Created);

        Assert.Equal(
            ("Ana García", email, Roles.Validator, true, (DateTimeOffset?)null, (string?)null),
            (created.DisplayName, created.Email, created.Role, created.Active, created.LastSeenAt, created.Locked));
        Assert.Equal([Roles.Validator], await RolesAsync(created.Id));
        using var door = await factory.CreateClientAsAsync(email);
        var scan = await door.PostAsJsonAsync(
            "/api/door/validate", new ValidateTicketRequest(Guid.NewGuid(), "SL1.x.y"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, scan.StatusCode); // past authorization: no such screening
    }

    [Theory]
    [InlineData("customer", Password, null)]
    [InlineData("boss", Password, null)]
    [InlineData("validator", "short", null)]
    [InlineData("validator", "alllowercase1", null)]
    [InlineData("validator", Password, "not-an-email")]
    public async Task Creating_refuses_invalid_input(string role, string password, string? email)
    {
        var (_, admin) = await NewAdminAsync();
        var address = email ?? NewEmail();

        var response = await admin.PostAsJsonAsync(
            Users, new CreateStaffRequest(address, password, "New Starter", role), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await factory.WithDbAsync(db => db.Users.AnyAsync(u => u.Email == address, Ct)));
    }

    [Fact]
    public async Task Creating_refuses_an_email_that_exists_in_another_case()
    {
        var (_, admin) = await NewAdminAsync();
        var (_, email) = await NewUserAsync();

        var response = await admin.PostAsJsonAsync(Users, NewStaff(email: email.ToUpperInvariant()), Ct);

        Assert.Equal("email_taken", await ReasonAsync(response));
    }

    [Fact]
    public async Task Changing_the_role_applies_on_the_next_request()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, email) = await NewUserAsync();
        var before = await factory.LoginAsync(email);
        using var oldToken = ClientWith(before.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await oldToken.GetAsync("/api/auth/me", Ct)).StatusCode);

        var changed = await ReadAsync(await PutRoleAsync(admin, id, Roles.Admin));

        Assert.Equal(Roles.Admin, changed.Role);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldToken.GetAsync("/api/auth/me", Ct)).StatusCode);
        var after = await factory.LoginAsync(email);
        Assert.Equal([Roles.Admin], after.User.Roles);
        using var newToken = ClientWith(after.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await newToken.GetAsync("/api/admin/screenings", Ct)).StatusCode);
        Assert.Equal([Roles.Admin], await RolesAsync(id));
    }

    [Fact]
    public async Task Changing_the_role_leaves_exactly_one()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, _) = await NewUserAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await userManager.FindByIdAsync(id.ToString()))!;
            Assert.True((await userManager.AddToRoleAsync(user, Roles.Validator)).Succeeded);
        }

        var changed = await ReadAsync(await PutRoleAsync(admin, id, Roles.Validator));

        Assert.Equal(Roles.Validator, changed.Role);
        Assert.Equal([Roles.Validator], await RolesAsync(id));
    }

    [Fact]
    public async Task Deactivating_and_reactivating()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, email) = await NewUserAsync();
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(new Order
            {
                Id = Guid.NewGuid(),
                UserId = id,
                ScreeningId = screening.Id,
                HoldId = Guid.NewGuid(),
                Amount = 8.50m,
                Status = OrderStatus.Expired,
                Provider = PaymentProviders.Simulated,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        });
        Task<List<string>> OrdersAsync() => factory.WithDbAsync(db => db.Orders.AsNoTracking()
            .Where(o => o.UserId == id)
            .Select(o => $"{o.Id} {o.Status} {o.Amount}")
            .ToListAsync(Ct));
        var orders = await OrdersAsync();
        var auth = await factory.LoginAsync(email);
        using var token = ClientWith(auth.AccessToken);

        var off = await ReadAsync(await PostAsync(admin, id, "deactivate"));

        Assert.False(off.Active);
        Assert.Equal(HttpStatusCode.Unauthorized, (await token.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(email));

        var on = await ReadAsync(await PostAsync(admin, id, "activate"));

        Assert.True(on.Active);
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(email));
        Assert.Equal(orders, await OrdersAsync());
        Assert.Single(orders);
    }

    [Fact]
    public async Task Reactivating_drops_a_session_left_by_a_sign_in_in_flight()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, _) = await NewUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var loaded = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>()
            .FindByIdAsync(id.ToString()))!;
        await ReadAsync(await PostAsync(admin, id, "deactivate"));
        // The sign-in had passed its checks before the deactivation and stores its refresh token after it.
        var late = await scope.ServiceProvider.GetRequiredService<TokenService>().IssueAsync(loaded, Ct);

        await ReadAsync(await PostAsync(admin, id, "activate"));

        using var client = factory.CreateClient();
        var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(late.RefreshToken), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Nobody_changes_their_own_account()
    {
        var (id, admin) = await NewAdminAsync();

        Assert.Equal("own_account", await ReasonAsync(await PutRoleAsync(admin, id, Roles.Customer)));
        Assert.Equal("own_account", await ReasonAsync(await PutRoleAsync(admin, id, Roles.Admin)));
        Assert.Equal("own_account", await ReasonAsync(await PostAsync(admin, id, "deactivate")));
        Assert.Equal("own_account", await ReasonAsync(await PostAsync(admin, id, "activate")));
        Assert.Equal([Roles.Admin], await RolesAsync(id));
        Assert.Null((await StoredUserAsync(id)).DeactivatedAt);
    }

    [Theory]
    [InlineData("customer@seatline.dev", Roles.Customer)]
    [InlineData("admin@seatline.dev", Roles.Admin)]
    [InlineData("validator@seatline.dev", Roles.Validator)]
    public async Task Demo_accounts_are_locked(string email, string role)
    {
        var (_, admin) = await NewAdminAsync();
        var id = await IdOfAsync(email);
        var other = role == Roles.Customer ? Roles.Validator : Roles.Customer;

        Assert.Equal("demo_account", await ReasonAsync(await PutRoleAsync(admin, id, other)));
        Assert.Equal("demo_account", await ReasonAsync(await PostAsync(admin, id, "deactivate")));
        Assert.Equal("demo_account", await ReasonAsync(await PostAsync(admin, id, "activate")));
        Assert.Equal([role], await RolesAsync(id));
        Assert.Null((await StoredUserAsync(id)).DeactivatedAt);
    }

    [Fact]
    public async Task Demo_accounts_are_not_locked_without_demo_users()
    {
        var (_, email) = await NewUserAsync(Roles.Admin);
        var id = await IdOfAsync("validator@seatline.dev");
        await using var unseeded = factory.WithWebHostBuilder(b => b.UseSetting("Seed:DemoUsers", "false"));
        using var admin = unseeded.CreateClient();
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", (await factory.LoginAsync(email)).AccessToken);

        // The role it already has: past the locks without touching the shared demo account.
        var unchanged = await ReadAsync(await PutRoleAsync(admin, id, Roles.Validator));

        Assert.Null(unchanged.Locked);
    }

    [Fact]
    public async Task Repeating_a_change_does_nothing()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);
        using var token = ClientWith(auth.AccessToken);
        var version = (await StoredUserAsync(id)).SessionVersion;

        var same = await ReadAsync(await PutRoleAsync(admin, id, Roles.Customer));
        var stillOn = await ReadAsync(await PostAsync(admin, id, "activate"));

        Assert.Equal((Roles.Customer, true), (same.Role, stillOn.Active));
        Assert.Equal(HttpStatusCode.OK, (await token.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(version, (await StoredUserAsync(id)).SessionVersion);
        Assert.Empty(await EntriesAsync(id));

        await ReadAsync(await PostAsync(admin, id, "deactivate"));
        var first = await StoredUserAsync(id);
        var again = await ReadAsync(await PostAsync(admin, id, "deactivate"));

        var second = await StoredUserAsync(id);
        Assert.False(again.Active);
        Assert.Equal(
            (first.DeactivatedAt, first.SessionVersion, first.ConcurrencyStamp),
            (second.DeactivatedAt, second.SessionVersion, second.ConcurrencyStamp));
        Assert.Single(await EntriesAsync(id));
    }

    [Fact]
    public async Task Two_admins_demoting_each_other_leave_one()
    {
        for (var round = 0; round < 10; round++)
        {
            var (firstId, first) = await NewAdminAsync();
            var (secondId, second) = await NewAdminAsync();

            var responses = await Task.WhenAll(
                PutRoleAsync(first, secondId, Roles.Customer),
                PutRoleAsync(second, firstId, Roles.Customer));

            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            string[] roles = [.. await RolesAsync(firstId), .. await RolesAsync(secondId)];
            Assert.Single(roles, Roles.Admin);
        }
    }

    [Fact]
    public async Task An_admin_demoted_while_their_request_waits_is_refused()
    {
        var (actorId, actor) = await NewAdminAsync();
        var (targetId, _) = await NewUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.StaffChanges(), Ct);

        // Authenticated while still an admin, then queued behind the change that demotes them.
        var request = PostAsync(actor, targetId, "deactivate");
        await WaitForABlockedQueryAsync();
        await db.UserRoles.Where(ur => ur.UserId == actorId).ExecuteDeleteAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Forbidden, (await request).StatusCode);
        Assert.Null((await StoredUserAsync(targetId)).DeactivatedAt);
    }

    [Fact]
    public async Task A_stale_identity_save_cannot_undo_a_deactivation()
    {
        var (_, admin) = await NewAdminAsync();
        var (id, _) = await NewUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var stale = (await userManager.FindByIdAsync(id.ToString()))!;

        await ReadAsync(await PostAsync(admin, id, "deactivate"));
        var result = await userManager.UpdateAsync(stale);

        Assert.Equal(["ConcurrencyFailure"], result.Errors.Select(e => e.Code));
        Assert.NotNull((await StoredUserAsync(id)).DeactivatedAt);
    }

    [Fact]
    public async Task Each_change_writes_one_entry()
    {
        var (adminId, admin) = await NewAdminAsync();
        var email = NewEmail();
        var created = await ReadAsync(
            await admin.PostAsJsonAsync(Users, NewStaff(email: email), Ct), HttpStatusCode.Created);
        await ReadAsync(await PutRoleAsync(admin, created.Id, Roles.Admin));
        await ReadAsync(await PostAsync(admin, created.Id, "deactivate"));
        await ReadAsync(await PostAsync(admin, created.Id, "activate"));

        var entries = await EntriesAsync(created.Id);

        // Matched by action, not by time: the machine clock can step back between two changes.
        string[] actions = ["user.created", "user.role_changed", "user.deactivated", "user.activated"];
        var byAction = entries.ToDictionary(e => e.Action);
        Assert.Equal(actions.Order(), byAction.Keys.Order());
        // Compared as JSON: jsonb does not keep the key order.
        string[] data = ["""{"role":"validator"}""", """{"from":"validator","to":"admin"}""", "{}", "{}"];
        Assert.All(actions.Zip(data), pair => Assert.True(
            JsonElement.DeepEquals(
                JsonDocument.Parse(pair.Second).RootElement, JsonDocument.Parse(byAction[pair.First].Data).RootElement),
            byAction[pair.First].Data));
        var actorName = (await StoredUserAsync(adminId)).DisplayName;
        Assert.All(entries, e =>
        {
            Assert.Equal(("New Starter", (Guid?)adminId, actorName), (e.SubjectLabel, e.ActorId, e.ActorName));
            var row = JsonSerializer.Serialize(e);
            Assert.DoesNotContain(email, row, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Password, row, StringComparison.Ordinal);
        });

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var page = (await admin.GetFromJsonAsync<ActivityPageDto>(
            $"/api/admin/activity?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}"
            + $"&actor={adminId}&category=users",
            Ct))!;
        Assert.Equal(entries.Select(e => e.Id).Order(), page.Entries.Select(e => e.Id).Order());
    }

    [Fact]
    public async Task An_unknown_account_is_404()
    {
        var (_, admin) = await NewAdminAsync();
        var id = Guid.NewGuid();

        foreach (var response in new[]
        {
            await PutRoleAsync(admin, id, Roles.Admin),
            await PostAsync(admin, id, "deactivate"),
            await PostAsync(admin, id, "activate"),
        })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            // The endpoint answered, not the router.
            var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
            Assert.Equal("Account not found.", problem.Title);
        }
    }

    private async Task WaitForABlockedQueryAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var blocked = await factory.WithDbAsync(db => db.Database
                .SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_stat_activity
                    WHERE wait_event_type = 'Lock' AND datname = current_database()
                    """)
                .SingleAsync(Ct));
            if (blocked > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("No query ever waited on a lock.");
    }
}
