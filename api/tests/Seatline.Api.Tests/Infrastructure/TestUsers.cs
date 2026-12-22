using System.Net.Http.Headers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Auth;
using Seatline.Api.Data;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Creates throwaway accounts directly (no HTTP login, so auth rate limits never interfere).</summary>
public static class TestUsers
{
    public static async Task<IReadOnlyList<(Guid UserId, HttpClient Client)>> CreateCustomersAsync(
        SeatlineApiFactory factory, int count)
    {
        var ct = TestContext.Current.CancellationToken;
        var users = new List<(Guid, HttpClient)>(count);
        await using var scope = factory.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var tokens = scope.ServiceProvider.GetRequiredService<TokenService>();

        for (var i = 0; i < count; i++)
        {
            var user = await AddUserAsync(userManager, Roles.Customer);

            var auth = await tokens.IssueAsync(user, ct);
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
            users.Add((user.Id, client));
        }

        return users;
    }

    /// <summary>A throwaway account with the demo password that has never signed in.</summary>
    public static async Task<(Guid UserId, string Email)> CreateAsync(SeatlineApiFactory factory, string role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var user = await AddUserAsync(scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), role);
        return (user.Id, user.Email!);
    }

    private static async Task<AppUser> AddUserAsync(UserManager<AppUser> userManager, string role)
    {
        var email = $"{role}-{Guid.NewGuid():N}@test.seatline.dev";
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = $"Test {role}",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        Check(await userManager.CreateAsync(user, SeatlineApiFactory.DemoPassword));
        Check(await userManager.AddToRoleAsync(user, role));
        return user;
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
        }
    }
}
