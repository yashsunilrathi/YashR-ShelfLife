using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShelfLife.Lending.Application;

namespace ShelfLife.Lending.Infrastructure;

/// <summary>
/// In-process overdue scanner hosted by the API, alongside the other background workers
/// (outbox relay, notification dispatch, insights projection). Periodically runs
/// <see cref="SendOverdueRemindersHandler"/>, which marks Active loans past their due date as
/// Overdue and raises the overdue event (once per loan, guarded by ReminderSentAt) into the
/// existing outbox → notification + insights pipeline.
/// <para>
/// The same handler is also packaged as a dedicated worker service
/// (Workers/ShelfLife.OverdueWorker) for when the scan needs to scale out independently.
/// </para>
/// </summary>
public sealed class OverdueReminderHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OverdueReminderHostedService> _logger;
    private readonly TimeSpan _interval;

    public OverdueReminderHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<OverdueReminderHostedService> logger,
        IConfiguration config)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        // Defaults to a daily sweep; Overdue:IntervalSeconds overrides it (testing/demos).
        _interval = TimeSpan.FromSeconds(config.GetValue("Overdue:IntervalSeconds", 86400));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<SendOverdueRemindersHandler>();
                var reminded = await handler.HandleAsync(stoppingToken);
                if (reminded > 0)
                    _logger.LogInformation("Overdue sweep raised {Count} overdue reminder(s)", reminded);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unhandled error in OverdueReminderHostedService");
            }
        }
    }
}
