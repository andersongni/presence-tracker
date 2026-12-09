using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PresenceTracker.Persistence;

namespace PresenceTracker.Infrastructure;

public sealed class BackupScheduler(IDatabaseBackupService backupService, ILogger<BackupScheduler> logger) : BackgroundService
{
    /// <summary>Overridable for tests; production uses 24 hours.</summary>
    internal TimeSpan Period { get; init; } = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Period);
        while (await WaitForTickAsync(timer, stoppingToken))
        {
            try { await backupService.CreateBackupAsync(stoppingToken); }
            catch (Exception exception)
            {
                logger.LogError(exception, "Erro no backup periódico; uma nova tentativa ocorrerá no próximo ciclo.");
            }
        }
    }

    private static async ValueTask<bool> WaitForTickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
