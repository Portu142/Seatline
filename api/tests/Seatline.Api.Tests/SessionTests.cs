using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SessionTests(SeatlineApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<(Guid UserId, string Email)> NewUserAsync(string role = Roles.Customer) =>
        TestUsers.CreateAsync(factory, role);

    private async Task CloseSessionsAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TokenService>().CloseSessionsAsync(userId, Ct);
    }

    private Task DeactivateAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeactivatedAt, DateTimeOffset.UtcNow), Ct));

    private Task<AppUser> StoredUserAsync(Guid userId) =>
        factory.WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, Ct));

    private async Task<HttpStatusCode> GetAsync(string path, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return (await _client.SendAsync(request, Ct)).StatusCode;
    }

    private Task<HttpStatusCode> MeAsync(string accessToken) => GetAsync("/api/auth/me", accessToken);

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        _client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken), Ct);

    private async Task<(HttpStatusCode Status, string? Title)> SignInAsync(string email, string password)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        return (response.StatusCode, problem!.Title);
    }

    [Fact]
    public async Task Closing_sessions_rejects_the_access_token_at_once()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(auth.AccessToken));

        await CloseSessionsAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(auth.AccessToken));
    }

    [Fact]
    public async Task Closing_sessions_rejects_the_refresh_token()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await CloseSessionsAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(auth.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task An_old_device_does_not_end_the_new_session()
    {
        var (userId, email) = await NewUserAsync();
        var oldDevice = await factory.LoginAsync(email);
        await CloseSessionsAsync(userId);
        var newDevice = await factory.LoginAsync(email);

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(oldDevice.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(newDevice.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task A_deactivated_account_cannot_sign_in()
    {
        var (userId, email) = await NewUserAsync();
        await DeactivateAsync(userId);

        Assert.Equal(
            (HttpStatusCode.Unauthorized, "Account deactivated"),
            await SignInAsync(email, SeatlineApiFactory.DemoPassword));
        Assert.Equal(
            (HttpStatusCode.Unauthorized, "Invalid credentials"),
            await SignInAsync(email, "WrongPassword1"));
    }

    [Fact]
    public async Task A_deactivated_account_cannot_refresh_or_use_its_token()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await DeactivateAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(auth.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(auth.AccessToken));
    }

    [Fact]
    public async Task A_token_without_a_session_version_is_rejected()
    {
        var (userId, _) = await NewUserAsync();
        var jwt = factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
        string Sign(params Claim[] extra) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()), .. extra]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)), SecurityAlgorithms.HmacSha256),
        });

        // The same token with the version is accepted, so the 401 is about the missing claim.
        Assert.Equal(HttpStatusCode.OK, await MeAsync(Sign(new Claim("sv", "0"))));
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Sign()));
    }

    [Fact]
    public async Task Signing_in_and_refreshing_record_the_last_access()
    {
        var (userId, email) = await NewUserAsync();
        Assert.Null((await StoredUserAsync(userId)).LastSeenAt);

        var auth = await factory.LoginAsync(email);
        var afterSignIn = (await StoredUserAsync(userId)).LastSeenAt;
        Assert.NotNull(afterSignIn);

        (await RefreshAsync(auth.RefreshToken)).EnsureSuccessStatusCode();
        var afterRefresh = (await StoredUserAsync(userId)).LastSeenAt;
        Assert.True(afterRefresh >= afterSignIn);
    }

    [Fact]
    public async Task An_anonymous_endpoint_still_answers_a_closed_session()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await CloseSessionsAsync(userId);

        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/movies", auth.AccessToken));
    }

    [Fact]
    public async Task The_hub_ignores_a_closed_session_sent_in_the_query_string()
    {
        var (userId, email) = await NewUserAsync(Roles.Validator);
        var token = (await factory.LoginAsync(email)).AccessToken;
        await CloseSessionsAsync(userId);

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(factory.Server.BaseAddress, $"/hubs/seats?access_token={Uri.EscapeDataString(token)}"),
                options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.Transports = HttpTransportType.LongPolling;
                })
            .Build();
        await connection.StartAsync(Ct);

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("WatchOccupancy", Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Closing_sessions_keeps_a_user_already_loaded_in_the_context_current()
    {
        var (userId, _) = await NewUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = (await userManager.FindByIdAsync(userId.ToString()))!;

        await scope.ServiceProvider.GetRequiredService<TokenService>().CloseSessionsAsync(userId, Ct);
        user.DisplayName = "Renamed after closing";
        var result = await userManager.UpdateAsync(user);

        Assert.True(result.Succeeded);
        var stored = await StoredUserAsync(userId);
        Assert.Equal(("Renamed after closing", 1), (stored.DisplayName, stored.SessionVersion));
    }

    [Fact]
    public async Task A_user_loaded_before_closing_cannot_write_the_old_version_back()
    {
        var (userId, _) = await NewUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var stale = (await userManager.FindByIdAsync(userId.ToString()))!;

        await CloseSessionsAsync(userId);
        var result = await userManager.UpdateAsync(stale);

        Assert.False(result.Succeeded);
        Assert.Equal(1, (await StoredUserAsync(userId)).SessionVersion);
    }

    [Fact]
    public async Task Closing_sessions_is_undone_with_the_callers_transaction()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await scope.ServiceProvider.GetRequiredService<TokenService>().CloseSessionsAsync(userId, Ct);
            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, await MeAsync(auth.AccessToken));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(auth.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task A_refresh_that_overlaps_the_closing_is_refused()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<TokenService>().CloseSessionsAsync(userId, Ct);

        // The refresh still sees the token, then waits on the user row, which the closing has updated and not committed.
        var refresh = RefreshAsync(auth.RefreshToken);
        await WaitForABlockedQueryAsync();
        await transaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, (await refresh).StatusCode);
    }

    [Fact]
    public async Task A_repeated_refresh_that_overlaps_a_deactivation_is_refused()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);
        (await RefreshAsync(auth.RefreshToken)).EnsureSuccessStatusCode();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeactivatedAt, DateTimeOffset.UtcNow), Ct);

        // Within the grace, so only the deactivation it waits for can refuse it.
        var refresh = RefreshAsync(auth.RefreshToken);
        await factory.WaitUntilBlockedByAsync(db, refresh);
        await transaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, (await refresh).StatusCode);
        Assert.Equal(0, await UsableTokensAsync(userId));
    }

    [Fact]
    public async Task Closing_sessions_also_ends_the_one_a_refresh_under_way_is_creating()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await WhileARefreshIsUnderWayAsync(auth, () => CloseSessionsAsync(userId));

        Assert.Equal(0, await UsableTokensAsync(userId));
    }

    [Fact]
    public async Task Signing_out_also_ends_the_session_a_refresh_under_way_is_creating()
    {
        var (userId, email) = await NewUserAsync();
        var auth = await factory.LoginAsync(email);

        await WhileARefreshIsUnderWayAsync(auth, async () =>
        {
            var logout = await _client.PostAsJsonAsync(
                "/api/auth/logout", new RefreshRequest(auth.RefreshToken), Ct);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        });

        Assert.Equal(0, await UsableTokensAsync(userId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(auth.RefreshToken)).StatusCode);
    }

    private Task<int> UsableTokensAsync(Guid userId) => factory.WithDbAsync(db =>
        db.RefreshTokens.CountAsync(t => t.UserId == userId && t.RevokedAt == null, Ct));

    /// <summary>
    /// Stops a refresh when it is about to write, by holding the row of its token, starts <paramref name="action"/>,
    /// and lets both go once the second waits too.
    /// </summary>
    private async Task WhileARefreshIsUnderWayAsync(AuthResponse auth, Func<Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "RefreshTokens" WHERE "UserId" = {auth.User.Id} FOR UPDATE""", Ct);

        var refresh = RefreshAsync(auth.RefreshToken);
        await factory.WaitUntilBlockedByAsync(db, refresh);
        var second = action();
        await WaitForABlockedQueryAsync(waiters: 2);
        await transaction.CommitAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, (await refresh).StatusCode);
        await second;
    }

    private async Task WaitForABlockedQueryAsync(int waiters = 1)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var blocked = await factory.WithDbAsync(db => db.Database
                .SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_stat_activity
                    WHERE wait_event_type = 'Lock' AND datname = current_database()
                    """)
                .SingleAsync(Ct));
            if (blocked >= waiters)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail($"There were never {waiters} queries waiting on a lock.");
    }
}
