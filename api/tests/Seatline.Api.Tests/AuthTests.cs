using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Seatline.Api.Auth;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AuthTests(SeatlineApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Register_creates_a_customer_and_returns_tokens()
    {
        var email = NewEmail();

        var response = await _client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, "Password123", "Ada Lovelace"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(auth);
        Assert.False(string.IsNullOrWhiteSpace(auth.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(auth.RefreshToken));
        Assert.Equal(email, auth.User.Email);
        Assert.Equal([Roles.Customer], auth.User.Roles);
    }

    [Fact]
    public async Task Register_with_an_existing_email_returns_409()
    {
        var email = NewEmail();
        var request = new RegisterRequest(email, "Password123", "First");
        (await _client.PostAsJsonAsync("/api/auth/register", request, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var second = await _client.PostAsJsonAsync("/api/auth/register", request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Theory]
    [InlineData("not-an-email", "Password123", "Name")]
    [InlineData("valid@example.com", "short", "Name")]
    [InlineData("valid@example.com", "Password123", "")]
    public async Task Register_rejects_invalid_input_with_400(string email, string password, string displayName)
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, password, displayName), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Registered_user_can_log_in_and_read_their_profile()
    {
        var email = NewEmail();
        (await _client.PostAsJsonAsync(
            "/api/auth/register", new RegisterRequest(email, "Password123", "Grace Hopper"), TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        var login = await _client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(email, "Password123"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(TestContext.Current.CancellationToken))!;

        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var profile = await _client.SendAsync(me, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        var user = await profile.Content.ReadFromJsonAsync<UserDto>(TestContext.Current.CancellationToken);
        Assert.Equal("Grace Hopper", user!.DisplayName);
    }

    [Fact]
    public async Task Login_with_wrong_password_returns_401()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("customer@seatline.dev", "WrongPassword1"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_unknown_email_returns_401()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(NewEmail(), "Password123"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_without_a_token_returns_401()
    {
        var response = await _client.GetAsync("/api/auth/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_with_a_tampered_token_returns_401()
    {
        var auth = await factory.LoginAsync("customer@seatline.dev");
        var tampered = auth.AccessToken[..^4] + (auth.AccessToken.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tampered);
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_the_token_and_the_old_one_stops_working()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var second = await api.RefreshAsync(first);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);

        api.Clock.Advance(TimeSpan.FromSeconds(61));
        await api.AssertRefusedAsync(first);

        // Reusing a rotated token looks like theft, so the whole token family is revoked.
        await api.AssertRefusedAsync(second);
    }

    // --- A renewal repeated because its answer was lost --------------------------------------------

    [Fact]
    public async Task A_renewal_repeated_within_60_seconds_gives_a_pair_that_works()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var otherDevice = await api.LoginAsync(first.User.Email);
        var lost = await api.RefreshAsync(first);

        api.Clock.Advance(TimeSpan.FromSeconds(60));
        var repeated = await api.RefreshAsync(first);

        Assert.NotEqual(lost.RefreshToken, repeated.RefreshToken);
        await api.RefreshAsync(repeated);
        await api.RefreshAsync(otherDevice);
    }

    [Fact]
    public async Task A_superseded_replacement_has_its_own_60_seconds()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var superseded = await api.RefreshAsync(first);
        api.Clock.Advance(TimeSpan.FromSeconds(50));
        await api.RefreshAsync(first);

        // 100 seconds after the first renewal, but 50 after the one that superseded it.
        api.Clock.Advance(TimeSpan.FromSeconds(50));
        var latest = await api.RefreshAsync(superseded);

        await api.RefreshAsync(latest);
    }

    [Fact]
    public async Task A_superseded_replacement_reused_after_its_60_seconds_ends_every_session()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var superseded = await api.RefreshAsync(first);
        var current = await api.RefreshAsync(first);

        api.Clock.Advance(TimeSpan.FromSeconds(61));
        await api.AssertRefusedAsync(superseded);

        await api.AssertRefusedAsync(current);
    }

    [Fact]
    public async Task Repeating_a_renewal_does_not_extend_its_60_seconds()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        await api.RefreshAsync(first);
        api.Clock.Advance(TimeSpan.FromSeconds(40));
        var current = await api.RefreshAsync(first);

        api.Clock.Advance(TimeSpan.FromSeconds(40));
        await api.AssertRefusedAsync(first);

        await api.AssertRefusedAsync(current);
    }

    [Fact]
    public async Task Once_the_replacement_has_renewed_the_old_token_ends_every_session()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var otherDevice = await api.LoginAsync(first.User.Email);
        var current = await api.RefreshAsync(await api.RefreshAsync(first));

        await api.AssertRefusedAsync(first);

        await api.AssertRefusedAsync(current);
        await api.AssertRefusedAsync(otherDevice);
    }

    [Fact]
    public async Task A_renewal_made_just_before_the_token_expired_can_be_repeated_just_after()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        api.Clock.Advance(first.RefreshTokenExpiresAt - api.Clock.GetUtcNow() - TimeSpan.FromSeconds(10));
        await api.RefreshAsync(first);

        api.Clock.Advance(TimeSpan.FromSeconds(20));

        await api.RefreshAsync(first);
    }

    [Fact]
    public async Task Signing_out_with_the_replacement_ends_the_grace_of_the_old_token()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var second = await api.RefreshAsync(first);

        await api.LogoutAsync(second);

        await api.AssertRefusedAsync(first);
    }

    [Fact]
    public async Task Signing_out_with_a_token_whose_renewal_was_lost_ends_that_session()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var otherDevice = await api.LoginAsync(first.User.Email);
        await api.RefreshAsync(first);

        await api.LogoutAsync(first);

        // Neither the token nor the replacement that never arrived can renew; the other device is still signed in.
        Assert.Equal([Hash(otherDevice.RefreshToken)], await UsableTokensAsync(first.User.Id));
        await api.AssertRefusedAsync(first);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_out_with_a_reused_token_ends_every_session(bool thiefRenewedAgain)
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        await api.LoginAsync(first.User.Email);
        var owner = await api.RefreshAsync(first);
        var thief = await api.RefreshAsync(first);
        if (thiefRenewedAgain)
        {
            await api.RefreshAsync(thief); // the replacement of the owner's token is used, still within its grace
        }
        else
        {
            api.Clock.Advance(TimeSpan.FromSeconds(61));
        }

        await api.LogoutAsync(owner);

        Assert.Empty(await UsableTokensAsync(first.User.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_out_twice_does_not_end_the_other_sessions(bool renewalWasLost)
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        var otherDevice = await api.LoginAsync(first.User.Email);
        if (renewalWasLost)
        {
            await api.RefreshAsync(first);
        }

        await api.LogoutAsync(first);
        await api.LogoutAsync(first);

        Assert.Equal([Hash(otherDevice.RefreshToken)], await UsableTokensAsync(first.User.Id));
    }

    [Theory]
    [InlineData("deactivated")]
    [InlineData("locked")]
    [InlineData("closed")]
    public async Task There_is_no_grace_for_an_account_that_may_not_renew(string state)
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();
        await api.RefreshAsync(first);
        var user = first.User.Id;
        var now = api.Clock.GetUtcNow();

        switch (state)
        {
            case "deactivated":
                await factory.WithDbAsync(db => db.Users.Where(u => u.Id == user)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeactivatedAt, now), Ct));
                break;
            case "locked":
                await factory.WithDbAsync(db => db.Users.Where(u => u.Id == user)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, now.AddMinutes(5)), Ct));
                break;
            default:
                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    await scope.ServiceProvider.GetRequiredService<TokenService>().CloseSessionsAsync(user, Ct);
                }

                break;
        }

        await api.AssertRefusedAsync(first);
        Assert.Empty(await UsableTokensAsync(user));
    }

    [Fact]
    public async Task Ten_renewals_at_once_all_answer_and_leave_one_usable_token()
    {
        await using var api = NewClockedHost();
        var first = await api.RegisterAsync();

        var pairs = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => api.RefreshAsync(first)));

        var usable = Assert.Single(await UsableTokensAsync(first.User.Id));
        var last = Assert.Single(pairs, pair => Hash(pair.RefreshToken) == usable);
        await api.RefreshAsync(last);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Task<List<string>> UsableTokensAsync(Guid userId) => factory.WithDbAsync(db => db.RefreshTokens
        .Where(t => t.UserId == userId && t.RevokedAt == null)
        .Select(t => t.TokenHash)
        .ToListAsync(Ct));

    /// <summary>The API with a clock the test moves. It starts at the current second, whole as the database keeps it.</summary>
    private ClockedHost NewClockedHost()
    {
        var clock = new FakeTimeProvider(
            DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return new ClockedHost(
            factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
                services => services.AddSingleton<TimeProvider>(clock))),
            clock);
    }

    private sealed class ClockedHost(WebApplicationFactory<Program> host, FakeTimeProvider clock) : IAsyncDisposable
    {
        private readonly HttpClient _client = host.CreateClient();

        public FakeTimeProvider Clock => clock;

        public ValueTask DisposeAsync() => host.DisposeAsync();

        public Task<AuthResponse> RegisterAsync() =>
            PostAsync("register", new RegisterRequest(NewEmail(), "Password123", "Renewing"), HttpStatusCode.Created);

        public Task<AuthResponse> LoginAsync(string email) =>
            PostAsync("login", new LoginRequest(email, "Password123"), HttpStatusCode.OK);

        public Task<AuthResponse> RefreshAsync(AuthResponse session) =>
            PostAsync("refresh", new RefreshRequest(session.RefreshToken), HttpStatusCode.OK);

        public async Task AssertRefusedAsync(AuthResponse session)
        {
            var response = await _client.PostAsJsonAsync(
                "/api/auth/refresh", new RefreshRequest(session.RefreshToken), Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        public async Task LogoutAsync(AuthResponse session)
        {
            var response = await _client.PostAsJsonAsync(
                "/api/auth/logout", new RefreshRequest(session.RefreshToken), Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        private async Task<AuthResponse> PostAsync<T>(string action, T request, HttpStatusCode expected)
        {
            var response = await _client.PostAsJsonAsync($"/api/auth/{action}", request, Ct);
            Assert.Equal(expected, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AuthResponse>(Ct))!;
        }
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var auth = await factory.LoginAsync("validator@seatline.dev");

        var logout = await _client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshRequest(auth.RefreshToken), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var refresh = await _client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(auth.RefreshToken), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }
}
