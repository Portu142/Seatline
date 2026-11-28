using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Data;

namespace Seatline.Api.Reservations;

/// <summary>
/// Periodically deletes holds whose time ran out. It is housekeeping only: holds already ignore expired
/// rows when someone takes their seat and <c>ConfirmHoldAsync</c> refuses them, so a late or failed sweep
/// never affects correctness.
/// </summary>
public sealed class ExpiredHoldsSweeper(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<HoldOptions> options,
    ILogger<ExpiredHoldsSweeper> logger) : BackgroundService
{
    /// <summary>Deletes every <c>Held</c> row whose <c>ExpiresAt</c> has passed and returns how many were removed.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();

        return await db.SeatReservations
            .Where(r => r.Status == ReservationStatus.Held && r.ExpiresAt <= now)
            .ExecuteDeleteAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.SweepIntervalSeconds), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var removed = await SweepOnceAsync(stoppingToken);
                    if (removed > 0)
                    {
                        logger.LogInformation("Swept {Count} expired seat reservations.", removed);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    logger.LogError(e, "Sweeping expired holds failed; retrying on the next tick.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
