using Microsoft.Extensions.Options;

namespace TheGrassIsGreener.Services;

/// <summary>
/// Runs the automatic billing checks on a timer (FR-06.4, UC-05 alt 1a): issues invoices for work completed before
/// this month, then assesses late fees and applies Service Holds to invoices past their due date. Both steps are safe
/// to repeat, so restarts or overlapping ticks never double-bill or double-charge fees.
/// </summary>
public sealed class BillingWorker(
    IServiceScopeFactory scopes,
    IOptions<BillingOptions> options,
    ILogger<BillingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let startup migrations and seeding finish first.
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);

            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.Value.WorkerIntervalMinutes)));
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Application is shutting down.
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var billing = scope.ServiceProvider.GetRequiredService<BillingService>();

            var created = await billing.GenerateMonthlyInvoicesAsync(ct);
            if (created > 0)
                logger.LogInformation("Billing run issued {Count} invoice(s).", created);

            var overdue = await billing.ProcessOverdueInvoicesAsync(ct);
            if (overdue > 0)
                logger.LogInformation("Overdue check marked {Count} invoice(s) overdue.", overdue);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Billing worker run failed; it will try again on the next tick.");
        }
    }
}
