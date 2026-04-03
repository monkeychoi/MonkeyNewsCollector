using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MonkeyNewsCollector.Application.Abstractions;
using MonkeyNewsCollector.Application.Configuration;
using MonkeyNewsCollector.Application.Services;
using MonkeyNewsCollector.Contracts;

namespace MonkeyNewsCollector.Worker;

public sealed class Worker(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<Worker> logger) : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly WorkerOptions _workerOptions = workerOptions.Value;
    private readonly ILogger<Worker> _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("News collection worker started. IntervalSeconds={IntervalSeconds}", _workerOptions.IntervalSeconds);

        if (_workerOptions.RunOnStartup)
        {
            await RunCollectionCycleAsync(stoppingToken);
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_workerOptions.IntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunCollectionCycleAsync(stoppingToken);
        }
    }

    private async Task RunCollectionCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var orchestrator = scope.ServiceProvider.GetRequiredService<INewsCollectionOrchestrator>();
            await orchestrator.RunOnceAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("News collection worker is stopping.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while running a collection cycle.");
        }
    }
}

public sealed class TelegramNotificationWorker(
    IServiceScopeFactory scopeFactory,
    INotificationQueue notificationQueue,
    IOptions<TelegramOptions> telegramOptions,
    ILogger<TelegramNotificationWorker> logger) : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly INotificationQueue _notificationQueue = notificationQueue;
    private readonly TelegramOptions _telegramOptions = telegramOptions.Value;
    private readonly ILogger<TelegramNotificationWorker> _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = await _notificationQueue.DequeueAsync(stoppingToken);
                await ProcessBatchAsync(batch, stoppingToken);

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(_telegramOptions.SendIntervalSeconds, 1)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogInformation("Telegram notification worker is stopping.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error while processing Telegram notification queue.");
            }
        }
    }

    private async Task ProcessBatchAsync(NotificationBatch batch, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var notifier = scope.ServiceProvider.GetRequiredService<ITelegramNotifier>();

        try
        {
            await notifier.SendAsync(new TelegramMessage
            {
                ChatId = batch.ChatId,
                Text = batch.MessageText,
                ParseMode = batch.ParseMode
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Telegram batch for {ArticleCount} articles.", batch.ArticleIds.Count);
        }
    }
}
