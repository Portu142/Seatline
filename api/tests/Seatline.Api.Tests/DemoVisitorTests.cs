using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Demo;
using Seatline.Api.Door;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Users;

namespace Seatline.Api.Tests;

/// <summary>
/// What a public demo hides from visitors and what it refuses from them. The public side runs on its own database
/// (<see cref="DemoResetFixture"/>), the "mode off" side on the shared one.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DemoVisitorTests(DemoResetFixture demo) : IClassFixture<DemoResetFixture>
{
    private const string Users = "/api/admin/users";
    private const string Movies = "/api/admin/movies";
    private const string AdminEmail = "admin@seatline.dev";
    private const string HttpsPoster = "https://example.com/poster.jpg";
    private const string Password = "Sup3rSecret!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SeatlineApiFactory Factory => demo.Factory;

    private WebApplicationFactory<Program> Host(bool publicDemo) => publicDemo ? demo.Host : Factory;

    private static async Task<T> WithDbAsync<T>(WebApplicationFactory<Program> host, Func<AppDbContext, Task<T>> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    private static async Task<HttpClient> SignedInAsync(
        WebApplicationFactory<Program> host, string email, string password = SeatlineApiFactory.DemoPassword)
    {
        var client = host.CreateClient();
        var response = await LoginAsync(client, email, password);
        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient client, string email, string name)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, Password, name), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
    }

    /// <summary>The body as text with the JSON escape of the mask's dots undone, so both forms can be looked for.</summary>
    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return body.Replace(@"\u2022", "•", StringComparison.Ordinal);
    }

    private static async Task<AdminUserPageDto> SearchAsync(HttpClient admin, string search) =>
        (await admin.GetFromJsonAsync<AdminUserPageDto>($"{Users}?search={Uri.EscapeDataString(search)}", Ct))!;

    // --- Hiding ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("marta@gmail.com", "m•••@gmail.com")]
    [InlineData("m@gmail.com", "•••@gmail.com")]
    [InlineData("admin@seatline.dev", "admin@seatline.dev")]
    [InlineData("ADMIN@seatline.dev", "ADMIN@seatline.dev")]
    [InlineData("Customer@Seatline.Dev", "Customer@Seatline.Dev")]
    [InlineData("validator@seatline.dev", "validator@seatline.dev")]
    [InlineData("audience-1@seatline.invalid", "audience-1@seatline.invalid")]
    [InlineData("walkin-1@SEATLINE.INVALID", "walkin-1@SEATLINE.INVALID")]
    [InlineData("eve@seatline.dev", "e•••@seatline.dev")]
    [InlineData(null, null)]
    public void Hides(string? email, string? shown)
    {
        var privacy = new DemoPrivacy(Options.Create(new DemoOptions { Public = true }));

        Assert.Equal(shown, privacy.Show(email));
    }

    private sealed record Visit(string[] Addresses, List<(string Request, string[] Shows, string Body)> Answers);

    /// <summary>
    /// A registered customer with an online order, a new staff account and a counter sale with an email, then every box
    /// office answer about them. <c>Shows</c> are the addresses (by index) each answer is about.
    /// </summary>
    private async Task<Visit> VisitAsync(WebApplicationFactory<Program> host)
    {
        var marker = $"v{Guid.NewGuid():N}";
        var customer = $"marta{marker}@gmail.com";
        var staff = $"nina{marker}@yahoo.com";
        var counter = $"pablo{marker}@outlook.com";
        string[] addresses = [customer, staff, counter];

        using var admin = await SignedInAsync(host, AdminEmail);
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, Factory.NextSlot());

        using var buyer = host.CreateClient();
        var auth = await RegisterAsync(buyer, customer, $"Marta {marker}");
        buyer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var holdResponse = await buyer.PostAsJsonAsync(
            $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([HallLayout.SeatId("B", 1)]), Ct);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
        var checkout = await buyer.PostAsync($"/api/holds/{hold.HoldId}/checkout", null, Ct);
        var online = (await checkout.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<PaymentEventHandler>();
            Assert.Equal(OrderStatus.Paid, await payments.HandlePaidAsync(online, $"pi_{online:N}", Ct));
        }

        var counterOrder = await CounterOrders.SellAsync(admin, screening.Id, "cash", counter, "A1", "A2");

        var answers = new List<(string, string[], string)>();
        async Task Ask(string request, Task<HttpResponseMessage> response, params string[] shows) =>
            answers.Add((request, shows, await BodyAsync(await response)));

        var created = await admin.PostAsJsonAsync(
            Users, new CreateStaffRequest(staff, Password, $"Nina {marker}", Roles.Validator), Ct);
        var staffId = (await created.Content.ReadFromJsonAsync<AdminUserDto>(Ct))!.Id;
        await Ask("POST users", Task.FromResult(created), staff);
        await Ask("PUT role", admin.PutAsJsonAsync(
            $"{Users}/{staffId}/role", new ChangeRoleRequest(Roles.Admin), Ct), staff);
        await Ask("POST deactivate", admin.PostAsync($"{Users}/{staffId}/deactivate", null, Ct), staff);
        await Ask("POST activate", admin.PostAsync($"{Users}/{staffId}/activate", null, Ct), staff);
        await Ask("GET users", admin.GetAsync($"{Users}?search={marker}", Ct), customer, staff);

        await Ask("GET orders customer", admin.GetAsync($"/api/admin/orders?email={customer}", Ct), customer);
        await Ask("GET orders counter", admin.GetAsync($"/api/admin/orders?email={counter}", Ct), counter);
        await Ask("GET orders code", admin.GetAsync($"/api/admin/orders?code={OrderCode.For(counterOrder)}", Ct), counter);
        var ticket = await WithDbAsync(host, db => db.Tickets.Where(t => t.OrderId == counterOrder)
            .Select(t => t.Id).FirstAsync(Ct));
        await Ask("POST cancel", admin.PostAsJsonAsync(
            $"/api/admin/orders/{counterOrder}/cancel", new CancelOrderRequest([ticket]), Ct), counter);

        // What a mail server answers can repeat the address, and a retry is logged with it.
        await WithDbAsync(host, async db =>
        {
            foreach (var row in await db.OutgoingEmails
                .Where(e => e.OrderId == online || e.OrderId == counterOrder).ToListAsync(Ct))
            {
                row.Status = OutgoingEmailStatus.Failed;
                row.Attempts = 1;
                row.LastError = $"550 5.1.1 <{row.To.ToUpperInvariant()}>: mailbox unavailable";
            }

            ActivityLog.Add(
                db, ActivityActor.System, ActivityActions.EmailRetried, counterOrder, OrderCode.For(counterOrder),
                new { to = counter }, DateTimeOffset.UtcNow);
            return await db.SaveChangesAsync(Ct);
        });
        var confirmation = await WithDbAsync(host, db => db.OutgoingEmails
            .Where(e => e.OrderId == online && e.Kind == OutgoingEmailKind.Confirmation)
            .Select(e => e.Id).SingleAsync(Ct));
        await Ask("GET emails", admin.GetAsync("/api/admin/emails", Ct), customer, counter);
        await Ask("GET emails/{id}", admin.GetAsync($"/api/admin/emails/{confirmation}", Ct), customer);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var range = $"from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}";
        await Ask("GET activity", admin.GetAsync($"/api/admin/activity?{range}", Ct), counter);
        var day = DateOnly.FromDateTime(screening.StartsAt.UtcDateTime);
        await Ask("GET sales.csv", admin.GetAsync(
            $"/api/admin/sales.csv?from={day.AddDays(-1):yyyy-MM-dd}&to={day.AddDays(1):yyyy-MM-dd}", Ct));

        // The buyer's own answers.
        await Ask("own GET me", buyer.GetAsync("/api/auth/me", Ct));
        await Ask("own GET email", buyer.GetAsync($"/api/orders/{online}/email", Ct));
        return new Visit(addresses, answers);
    }

    private static string Hidden(string email) => $"{email[0]}•••{email[email.IndexOf('@')..]}";

    [Fact]
    public async Task No_box_office_answer_contains_a_visitor_email()
    {
        var visit = await VisitAsync(demo.Host);

        foreach (var (request, shows, body) in visit.Answers.Where(a => !a.Request.StartsWith("own ")))
        {
            foreach (var address in visit.Addresses)
            {
                Assert.False(body.Contains(address, StringComparison.OrdinalIgnoreCase), $"{request}: {address} in {body}");
            }

            foreach (var address in shows)
            {
                Assert.True(body.Contains(Hidden(address)), $"{request}: no {Hidden(address)} in {body}");
            }
        }

        foreach (var (request, _, body) in visit.Answers.Where(a => a.Request.StartsWith("own ")))
        {
            Assert.True(body.Contains(visit.Addresses[0]), $"{request}: the buyer's own address is not whole");
        }
    }

    [Fact]
    public async Task With_the_mode_off_emails_are_whole()
    {
        var visit = await VisitAsync(Factory);

        foreach (var (request, shows, body) in visit.Answers)
        {
            foreach (var address in shows)
            {
                Assert.True(body.Contains(address, StringComparison.OrdinalIgnoreCase), $"{request}: no {address} in {body}");
            }

            Assert.False(body.Contains('•') && request != "own GET email", $"{request}: something is hidden in {body}");
        }
    }

    [Fact]
    public async Task Searching_part_of_a_hidden_email_finds_nothing()
    {
        var marker = $"s{Guid.NewGuid():N}";
        var email = $"marta{marker}@gmail.com";
        using var visitor = demo.Host.CreateClient();
        await RegisterAsync(visitor, email, $"Visitor {marker[..12]}");
        using var admin = await SignedInAsync(demo.Host, AdminEmail);

        foreach (var part in new[] { $"marta{marker}@g", $"marta{marker}", marker, $"{marker}@gmail.com", email[..^1], "@gmail.com" })
        {
            var none = await SearchAsync(admin, part);
            Assert.True(none.Total == 0 && none.Users.Count == 0, $"\"{part}\" found {none.Total}");
        }

        foreach (var whole in new[] { email, email.ToUpperInvariant(), $"  {email} " })
        {
            var found = await SearchAsync(admin, whole);
            Assert.Equal(1, found.Total);
            Assert.Equal(Hidden(email), Assert.Single(found.Users).Email);
        }

        Assert.Equal(1, (await SearchAsync(admin, $"visitor {marker[..12]}")).Total);
        Assert.Contains((await SearchAsync(admin, "admin@")).Users, u => u.Email == AdminEmail);
        Assert.Contains((await SearchAsync(admin, "SEATLINE.DEV")).Users, u => u.Email == AdminEmail);
    }

    [Fact]
    public async Task With_the_mode_off_part_of_an_email_is_enough()
    {
        var marker = $"o{Guid.NewGuid():N}";
        using var visitor = Factory.CreateClient();
        await RegisterAsync(visitor, $"marta{marker}@gmail.com", "Marta");
        using var admin = await SignedInAsync(Factory, AdminEmail);

        Assert.Equal(1, (await SearchAsync(admin, $"marta{marker}@g")).Total);
    }

    // --- Demo addresses --------------------------------------------------------------------------

    [Theory]
    [InlineData("validator@seatline.dev")]
    [InlineData("VALIDATOR@Seatline.DEV")]
    public async Task A_demo_address_cannot_be_taken_even_while_its_account_is_missing(string email)
    {
        const string normalized = "VALIDATOR@SEATLINE.DEV";
        await WithDbAsync(demo.Host, db => db.Users.Where(u => u.NormalizedEmail == normalized).ExecuteDeleteAsync(Ct));
        using var admin = await SignedInAsync(demo.Host, AdminEmail);
        using var visitor = demo.Host.CreateClient();
        var activity = await WithDbAsync(demo.Host, db => db.ActivityEntries.CountAsync(Ct));

        var registered = await visitor.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, Password, "Squatter"), Ct);
        var created = await admin.PostAsJsonAsync(
            Users, new CreateStaffRequest(email, Password, "Squatter", Roles.Admin), Ct);

        Assert.Equal(HttpStatusCode.Conflict, registered.StatusCode);
        Assert.Equal(
            "Email already registered", (await registered.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Title);
        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);
        var problem = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("reason").GetString();
        Assert.Equal("email_taken", problem);
        Assert.False(await WithDbAsync(demo.Host, db => db.Users.AnyAsync(u => u.NormalizedEmail == normalized, Ct)));
        Assert.Equal(activity, await WithDbAsync(demo.Host, db => db.ActivityEntries.CountAsync(Ct)));
    }

    // --- Posters ---------------------------------------------------------------------------------

    private static MovieRequest Film(string? poster) =>
        new($"Poster test {Guid.NewGuid():N}", "A synopsis.", 100, "12", poster);

    [Fact]
    public async Task Only_site_posters()
    {
        using var admin = await SignedInAsync(demo.Host, AdminEmail);

        var created = await admin.PostAsJsonAsync(Movies, Film("/posters/glass-orchard.svg"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var movie = (await created.Content.ReadFromJsonAsync<MovieDto>(Ct))!;
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync(Movies, Film(null), Ct)).StatusCode);

        var refused = await admin.PostAsJsonAsync(Movies, Film(HttpsPoster), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("PosterUrl", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"{Movies}/{movie.Id}", Film(HttpsPoster), Ct)).StatusCode);
    }

    [Fact]
    public async Task With_the_mode_off_any_https_poster_is_accepted()
    {
        using var admin = await SignedInAsync(Factory, AdminEmail);

        var created = await admin.PostAsJsonAsync(Movies, Film(HttpsPoster), Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    // --- Lockout ---------------------------------------------------------------------------------

    private static async Task FailAsync(HttpClient client, string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, email, "wrong-password")).StatusCode);
        }
    }

    [Fact]
    public async Task Wrong_passwords_never_lock_a_demo_account()
    {
        using var client = demo.Host.CreateClient();

        await FailAsync(client, "ADMIN@seatline.dev", 6);
        var demoLogin = await LoginAsync(client, AdminEmail, SeatlineApiFactory.DemoPassword);
        Assert.Equal(HttpStatusCode.OK, demoLogin.StatusCode);

        var visitor = $"lock{Guid.NewGuid():N}@gmail.com";
        await RegisterAsync(client, visitor, "Visitor");
        await FailAsync(client, visitor, 5);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, visitor, Password)).StatusCode);
    }

    [Fact]
    public async Task With_the_mode_off_a_demo_account_locks()
    {
        const string email = "validator@seatline.dev";
        using var client = Factory.CreateClient();
        try
        {
            await FailAsync(client, email, 5);

            var locked = await LoginAsync(client, email, SeatlineApiFactory.DemoPassword);
            Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        }
        finally
        {
            // The database is shared: the next test must find the account open.
            await WithDbAsync(Factory, db => db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(
                s => s.SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null).SetProperty(u => u.AccessFailedCount, 0), Ct));
        }
    }

    // --- Refresh tokens --------------------------------------------------------------------------

    private static async Task<AuthResponse> TokensAsync(HttpClient client, string email, string password)
    {
        var response = await LoginAsync(client, email, password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
    }

    private static async Task<AuthResponse> RefreshAsync(HttpClient client, AuthResponse session)
    {
        var response = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session.RefreshToken), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
    }

    /// <summary>
    /// A host whose clock the test moves. The one of the class must stand still: tokens issued ahead of the real time
    /// are not valid yet.
    /// </summary>
    private (WebApplicationFactory<Program> Host, FakeTimeProvider Clock) ClockedHost(bool publicDemo)
    {
        var clock = new FakeTimeProvider(demo.Now);
        var host = Host(publicDemo).WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton<TimeProvider>(clock)));
        return (host, clock);
    }

    private static readonly TimeSpan PastTheGrace = TimeSpan.FromSeconds(61);

    private static async Task AssertRefusedAsync(HttpClient client, AuthResponse session)
    {
        var response = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(session.RefreshToken), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Invalid refresh token", (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!.Title);
    }

    [Theory]
    [InlineData("customer@seatline.dev")]
    [InlineData(AdminEmail)]
    public async Task A_reused_token_of_a_demo_account_signs_nobody_else_out(string email)
    {
        var (host, clock) = ClockedHost(publicDemo: true);
        await using var _ = host;
        using var client = host.CreateClient();
        var first = await TokensAsync(client, email, SeatlineApiFactory.DemoPassword);
        var other = await TokensAsync(client, email, SeatlineApiFactory.DemoPassword);
        var rotated = await RefreshAsync(client, first);
        clock.Advance(PastTheGrace);

        await AssertRefusedAsync(client, first);

        // Before, the other visitor's unused token was revoked too, so using it signed out whoever came later.
        var later = await TokensAsync(client, email, SeatlineApiFactory.DemoPassword);
        await RefreshAsync(client, other);
        await RefreshAsync(client, later);
        await RefreshAsync(client, rotated);
        clock.Advance(PastTheGrace);
        await AssertRefusedAsync(client, first);
        await AssertRefusedAsync(client, other);
    }

    [Fact]
    public async Task A_repeated_renewal_of_a_demo_account_works_and_signs_nobody_else_out()
    {
        using var client = demo.Host.CreateClient(); // its clock stands still, so the repeat is within the grace
        var first = await TokensAsync(client, AdminEmail, SeatlineApiFactory.DemoPassword);
        var other = await TokensAsync(client, AdminEmail, SeatlineApiFactory.DemoPassword);
        await RefreshAsync(client, first);

        var repeated = await RefreshAsync(client, first);

        await RefreshAsync(client, repeated);
        await RefreshAsync(client, other);
    }

    [Fact]
    public async Task Signing_out_of_a_demo_account_with_a_reused_token_signs_nobody_else_out()
    {
        var (host, clock) = ClockedHost(publicDemo: true);
        await using var _ = host;
        using var client = host.CreateClient();
        var first = await TokensAsync(client, AdminEmail, SeatlineApiFactory.DemoPassword);
        var other = await TokensAsync(client, AdminEmail, SeatlineApiFactory.DemoPassword);
        await RefreshAsync(client, first);
        clock.Advance(PastTheGrace);

        var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(first.RefreshToken), Ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await RefreshAsync(client, other);
    }

    [Theory]
    [InlineData("customer@seatline.dev")]
    [InlineData(AdminEmail)]
    public async Task A_demo_account_token_reused_after_signing_out_signs_nobody_else_out(string email)
    {
        using var client = demo.Host.CreateClient();
        var gone = await TokensAsync(client, email, SeatlineApiFactory.DemoPassword);
        var other = await TokensAsync(client, email, SeatlineApiFactory.DemoPassword);
        var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(gone.RefreshToken), Ct);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        await AssertRefusedAsync(client, gone);

        await RefreshAsync(client, other);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "customer@seatline.dev")]
    [InlineData(false, AdminEmail)]
    public async Task A_reused_token_of_any_other_account_or_with_the_mode_off_ends_every_session(
        bool publicDemo, string? demoAccount)
    {
        var (host, clock) = ClockedHost(publicDemo);
        await using var _ = host;
        using var client = host.CreateClient();
        var email = demoAccount ?? $"theft{Guid.NewGuid():N}@gmail.com";
        var password = demoAccount is null ? Password : SeatlineApiFactory.DemoPassword;
        if (demoAccount is null)
        {
            await RegisterAsync(client, email, "Visitor");
        }

        var first = await TokensAsync(client, email, password);
        var other = await TokensAsync(client, email, password);
        var rotated = await RefreshAsync(client, first);
        clock.Advance(PastTheGrace);

        await AssertRefusedAsync(client, first);

        await AssertRefusedAsync(client, other);
        await AssertRefusedAsync(client, rotated);
    }

    // --- Rate limits -----------------------------------------------------------------------------

    private const string Purchases = "purchases";
    private const string Door = "door";
    private const int Limit = 3;

    private WebApplicationFactory<Program> LimitedHost(bool publicDemo)
    {
        var limit = Limit.ToString(CultureInfo.InvariantCulture);
        (string, string)[] settings =
            [("RateLimiting:HoldRequestsPerMinute", limit), ("RateLimiting:DoorRequestsPerMinute", limit)];
        return publicDemo
            ? demo.NewHost(settings)
            : Factory.WithWebHostBuilder(builder =>
            {
                foreach (var (key, value) in settings)
                {
                    builder.UseSetting(key, value);
                }
            });
    }

    /// <summary>A request under the limit, as the proxy in front of the API would pass it on. Any id is unknown.</summary>
    private static async Task<bool> IsLimitedAsync(HttpClient client, string limit, string address)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            limit == Door ? "/api/door/validate" : $"/api/orders/{Guid.NewGuid()}/cancel");
        request.Headers.Add("X-Forwarded-For", address);
        if (limit == Door)
        {
            request.Content = JsonContent.Create(new ValidateTicketRequest(Guid.NewGuid(), "unknown"));
        }

        using var response = await client.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        return response.StatusCode == HttpStatusCode.TooManyRequests;
    }

    private static async Task UseUpAsync(HttpClient client, string limit, string address)
    {
        for (var i = 0; i < Limit; i++)
        {
            Assert.False(await IsLimitedAsync(client, limit, address), $"request {i + 1} from {address}");
        }

        Assert.True(await IsLimitedAsync(client, limit, address), $"{address} is over the limit");
    }

    [Theory]
    [InlineData(Purchases, "customer@seatline.dev")]
    [InlineData(Purchases, AdminEmail)]
    [InlineData(Door, "validator@seatline.dev")]
    [InlineData(Door, AdminEmail)]
    public async Task Visitors_of_a_demo_account_do_not_share_its_limits(string limit, string email)
    {
        await using var host = LimitedHost(publicDemo: true);
        using var client = await SignedInAsync(host, email);

        await UseUpAsync(client, limit, "203.0.113.1");

        await UseUpAsync(client, limit, "203.0.113.2");
        // What the client itself put before the proxy's entry is not its address.
        Assert.True(await IsLimitedAsync(client, limit, "198.51.100.7, 203.0.113.1"));
    }

    [Fact]
    public async Task Changing_address_inside_an_ipv6_network_does_not_renew_a_demo_account_limit()
    {
        await using var host = LimitedHost(publicDemo: true);
        using var client = await SignedInAsync(host, "customer@seatline.dev");

        await UseUpAsync(client, Purchases, "2001:db8:0:1::1");

        Assert.True(await IsLimitedAsync(client, Purchases, "2001:db8:0:1:ffff::2"));
        Assert.False(await IsLimitedAsync(client, Purchases, "2001:db8:0:2::1"));
    }

    [Theory]
    [InlineData(Purchases, true, null)]
    [InlineData(Purchases, false, "customer@seatline.dev")]
    [InlineData(Door, false, "validator@seatline.dev")]
    public async Task Any_other_account_or_with_the_mode_off_is_limited_whatever_its_address(
        string limit, bool publicDemo, string? demoAccount)
    {
        await using var host = LimitedHost(publicDemo);
        var email = demoAccount ?? $"limit{Guid.NewGuid():N}@gmail.com";
        if (demoAccount is null)
        {
            using var visitor = host.CreateClient();
            await RegisterAsync(visitor, email, "Visitor");
        }

        using var client = await SignedInAsync(
            host, email, demoAccount is null ? Password : SeatlineApiFactory.DemoPassword);

        await UseUpAsync(client, limit, "203.0.113.1");

        Assert.True(await IsLimitedAsync(client, limit, "203.0.113.2"));
    }
}
