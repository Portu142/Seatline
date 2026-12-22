using Microsoft.Extensions.Options;

namespace Seatline.Api.Demo;

/// <summary>
/// Asks <see cref="DemoReset"/> once a minute whether the public demo is due, which also retries whatever failed. Does
/// nothing with the mode off. A failure is logged and never stops the host.
/// </summary>
public sealed partial class DemoResetService(
    DemoReset reset, IOptions<DemoOptions> options, TimeProvider clock, ILogger<DemoResetService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Public)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await reset.RunIfDueAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Resetting the public demo failed; retrying in a minute")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
