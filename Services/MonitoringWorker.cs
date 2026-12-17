namespace TheGrassIsGreener.Services;

/// <summary>
/// Once a minute, checks the audit log for repeated denied or failed access attempts and alerts IT Specialists
/// (Section 3.2.8.5). Failed sign-ins are also checked immediately when they happen.
/// </summary>
public sealed class MonitoringWorker(IServiceScopeFactory scopes, ILogger<MonitoringWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            do
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var monitoring = scope.ServiceProvider.GetRequiredService<ItMonitoringService>();
                    var raised = await monitoring.ScanForRepeatedUnauthorizedAccessAsync(stoppingToken);
                    if (raised > 0)
                        logger.LogWarning("Raised {Count} repeated-unauthorized-access alert(s).", raised);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Security scan failed; it will try again next minute.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Application is shutting down.
        }
    }
}
