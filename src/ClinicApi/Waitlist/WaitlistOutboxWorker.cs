using ClinicApi.Platform;

namespace ClinicApi.Waitlist;

public sealed class WaitlistOutboxWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<WaitlistOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Outbox:Enabled", true))
            return;

        var pollSeconds = configuration.GetValue("Outbox:PollSeconds", 2);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var outbox = scope.ServiceProvider.GetRequiredService<WaitlistOutbox>();
                await outbox.DispatchOnceAsync(stoppingToken);
                ClinicMetrics.SetOutboxLag(await outbox.GetLagSecondsAsync(stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Waitlist outbox dispatch failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
