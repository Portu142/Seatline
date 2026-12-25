using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Testcontainers.PostgreSql;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>
/// Boots the real API in memory against a real PostgreSQL started by Testcontainers.
/// One container is shared by every test in the "api" collection.
/// </summary>
public sealed class SeatlineApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "Seatline2026!";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("seatline_tests")
        .WithCommand("-c", "max_connections=300") // the concurrency tests open many pooled connections
        .Build();

    private long _slot;

    /// <summary>Every log entry written by the API (after the configured log level filters).</summary>
    public LogCapture Logs { get; } = new();

    /// <summary>Connection string of the shared container (database "seatline_tests").</summary>
    public string ConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync() => await _postgres.StartAsync();

    /// <summary>Unique, non-overlapping future start time. Tests share one database, so each takes its own slot.</summary>
    public DateTimeOffset NextSlot() =>
        new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(6 * (Interlocked.Increment(ref _slot) - 1));

    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
        builder.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789abcdef");
        builder.UseSetting("Tickets:SigningKey", "integration-tests-ticket-signing-key-0123456789");
        builder.UseSetting("Seed:DemoUsers", "true");
        builder.UseSetting("Seed:DemoCatalog", "false");
        builder.UseSetting("Seed:DemoPassword", DemoPassword);
        builder.UseSetting("RateLimiting:AuthRequestsPerMinute", "10000");
        builder.UseSetting("RateLimiting:HoldRequestsPerMinute", "10000");
        builder.UseSetting("RateLimiting:DoorRequestsPerMinute", "10000");
        builder.UseSetting("RateLimiting:OfflineScanRequestsPerMinute", "10000");

        // Many tests boot their own derived host and never dispose it; each host would keep a config file watcher
        // (inotify instance) alive, and the per-user limit (128 in WSL) runs out.
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");

        // Test screenings start years ahead (NextSlot); the door admits them now. DoorOpeningTests uses the real window.
        builder.UseSetting("Screenings:DoorOpensMinutesBefore", "100000000");

        // Tests sweep explicitly (SweepOnceAsync); a background tick would race them for the same rows.
        builder.UseSetting("Holds:SweepIntervalSeconds", "3600");

        // Same for the email sender (hosts with Email:Enabled): tests call SendDueAsync themselves.
        builder.UseSetting("Email:PollSeconds", "3600");
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
    }

    /// <summary>A derived host on the same database with extra service registrations (e.g. a fake payment gateway).</summary>
    public WebApplicationFactory<Program> WithPayments(Action<IServiceCollection> configure) =>
        WithWebHostBuilder(builder => builder.ConfigureTestServices(configure));

    public async Task<AuthResponse> LoginAsync(string email, string password = DemoPassword)
    {
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    public async Task<HttpClient> CreateClientAsAsync(string email)
    {
        var auth = await LoginAsync(email);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<SeatlineApiFactory>
{
    public const string Name = "api";
}
