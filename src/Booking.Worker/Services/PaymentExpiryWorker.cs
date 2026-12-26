namespace Booking.Worker.Services;

public class PaymentExpiryWorker(
    PaymentExpiryProcessor expiryProcessor,
    ILogger<PaymentExpiryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("PaymentExpiryWorker started (polling every {Seconds}s).", PollInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var count = await expiryProcessor.ExpireOverdueBatchAsync(stoppingToken);
                if (count > 0)
                {
                    logger.LogInformation("PaymentExpiryWorker reclaimed {Count} expired booking(s).", count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "PaymentExpiryWorker iteration failed; will retry.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("PaymentExpiryWorker stopped.");
    }
}
