using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShelfLife.Lending.Application;

namespace ShelfLife.Lending.Infrastructure;

/// <summary>
/// Periodically expires READY holds whose pickup window has closed, releases the copy
/// they reserved, and promotes the next member in the queue. Thin timer wrapper around
/// <see cref="ExpireReadyHoldsHandler"/>, which owns all the business logic and is unit /
/// integration tested directly.
/// </summary>
public sealed class HoldExpiryWorker : BackgroundService
{
    // Hold pickup windows are measured in days, so a coarse poll is sufficient. Delaying
    // before the first run keeps short-lived hosts (e.g. integration tests) from firing it.
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HoldExpiryWorker> _logger;

    public HoldExpiryWorker(IServiceScopeFactory scopeFactory, ILogger<HoldExpiryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<ExpireReadyHoldsHandler>();
                var expired = await handler.HandleAsync(stoppingToken);
                if (expired > 0)
                    _logger.LogInformation("Hold expiry cycle released {Count} expired READY hold(s)", expired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unhandled error in HoldExpiryWorker");
            }
        }
    }
}
