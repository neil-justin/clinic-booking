namespace ClinicApi.Data;

public sealed class RetentionPurgeWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<RetentionPurgeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Retention:Enabled", true))
            return;

        var interval = TimeSpan.FromHours(configuration.GetValue("Retention:IntervalHours", 24));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var purge = scope.ServiceProvider.GetRequiredService<RetentionPurge>();
                var result = await purge.PurgeAsync(stoppingToken);
                logger.LogInformation(
                    "Retention purge removed {WaitlistEntries} waitlist entries, queued {BookingArchiveJobs} booking archive jobs, {ProcessedOutboxMessages} processed outbox messages.",
                    result.WaitlistEntries,
                    result.BookingArchiveJobs,
                    result.ProcessedOutboxMessages);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Retention purge failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
