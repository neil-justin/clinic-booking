using ClinicApi.Domain;

namespace ClinicApi.Data;

public sealed class BookingArchiveWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<BookingArchiveWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Archive:Enabled", true))
            return;

        var pollSeconds = configuration.GetValue("Archive:PollSeconds", 5);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    using var scope = scopes.CreateScope();
                    var archive = scope.ServiceProvider.GetRequiredService<BookingArchive>();
                    var job = await archive.ProcessNextBatchAsync(stoppingToken);
                    if (job is null)
                        break;
                    if (job.Status == BookingArchiveStatus.Completed)
                    {
                        logger.LogInformation(
                            "Booking archive moved {MovedRows} rows for {MonthStartUtc:yyyy-MM}.",
                            job.MovedRows,
                            job.MonthStartUtc);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Booking archive failed.");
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
