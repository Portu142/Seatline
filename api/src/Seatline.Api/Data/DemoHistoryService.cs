using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Demo;
using Seatline.Api.Emails;
using Seatline.Api.Tickets;

namespace Seatline.Api.Data;

/// <summary>
/// Seeds the sixteen weeks of past demo sales (see <see cref="DemoSalesSeeder.SeedHistoryAsync"/>) once the host is
/// up, so a first start on an empty database does not wait for it: the fortnight is seeded during startup, the
/// history right after, in the background, then the demo activity (<see cref="DemoActivitySeeder"/>). Gated by the
/// same <c>Seed:DemoCatalog</c> setting, uses its own scope,
/// stops with the host and, like the other demo seeding, logs a failure instead of crashing (a later start resumes,
/// because every screening is filled at most once). In a public demo it seeds again after every reset, and never while
/// one is running (<see cref="DemoReset"/>), which also asks for it again while it has not finished.
/// </summary>
public sealed partial class DemoHistoryService(
    IServiceScopeFactory scopes,
    IConfiguration config,
    TimeProvider clock,
    IOptions<ScreeningOptions> screening,
    ILogger<DemoHistoryService> logger,
    DemoReset? reset = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seed = config.GetSection(SeedOptions.SectionName).Get<SeedOptions>() ?? new SeedOptions();
        if (!seed.DemoCatalog)
        {
            return;
        }

        await Task.Yield(); // never hold up the host start
        try
        {
            do
            {
                try
                {
                    await SeedAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LogSkipped(logger, e);
                }
            }
            while (reset is not null && await reset.WaitUntilHistoryWantedAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Creates the missing past screenings and fills them; exposed for tests.</summary>
    public Task<(int Created, int Filled)> SeedAsync(CancellationToken ct) =>
        reset is null ? SeedOnceAsync(ct) : reset.RunAloneAsync(() => SeedOnceAsync(ct), ct);

    private async Task<(int Created, int Filled)> SeedOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var publicDemo = reset is { IsPublic: true };
        var mark = publicDemo ? await db.DemoStates.AsNoTracking().SingleOrDefaultAsync(ct) : null;
        if (mark is { SeedingPending: true })
        {
            return (0, 0); // there is no complete demo to build on yet; the run that completes it asks for the history
        }

        var created = await DemoCatalogSeeder.SeedHistoryAsync(db, clock, screening.Value, ct);
        var filled = await DemoSalesSeeder.SeedHistoryAsync(
            db, scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), clock, screening.Value, ct);
        var entries = publicDemo && mark is not { HistoryPending: true }
            ? 0
            : await DemoActivitySeeder.SeedAsync(
                db,
                scope.ServiceProvider.GetRequiredService<TicketDocuments>(),
                scope.ServiceProvider.GetRequiredService<TicketEmailComposer>(),
                clock.GetUtcNow(),
                ct,
                publicDemo);
        LogSeeded(logger, created, filled, entries);
        return (created, filled);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Seeded demo history: {Created} past screenings created, {Filled} filled with sales, {Entries} activity entries")]
    private static partial void LogSeeded(ILogger logger, int created, int filled, int entries);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Demo history seeding failed and was skipped; the API runs without the remaining past sales")]
    private static partial void LogSkipped(ILogger logger, Exception exception);
}
