using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShelfLife.Lending.Application;
using System.Diagnostics;

namespace ShelfLife.OverdueWorker;

public sealed class OverdueReminderWorker : BackgroundService
{
    // Shared ActivitySource — registered in Program.cs so every span is exported.
    internal static readonly ActivitySource ActivitySource =
        new("ShelfLife.OverdueWorker", "1.0.0");

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OverdueReminderWorker> _logger;
    private readonly TimeSpan _interval;

    public OverdueReminderWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<OverdueReminderWorker> logger,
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
            await RunAsync(stoppingToken);
            await Task.Delay(_interval, stoppingToken);
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        // Root span for one overdue-check cycle. The SQL queries fired by the handler
        // become child spans via SqlClient instrumentation (Worker → DB in the trace).
        using var activity = ActivitySource.StartActivity(
            "OverdueWorker.ProcessCycle", ActivityKind.Server);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<SendOverdueRemindersHandler>();

        var reminded = await handler.HandleAsync(ct);
        activity?.SetTag("overdue.count", reminded);
        _logger.LogInformation("Overdue check: {Count} loan(s) reminded", reminded);
    }
}
