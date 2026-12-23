using Olga.Core.Application;

namespace Olga.Core.Worker;

public sealed class PrivacyDeletionWorker(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<PrivacyDeletionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<PrivacyDeletionService>();
                foreach (var id in await service.FindPendingAsync(stoppingToken))
                {
                    try { await service.ProcessAsync(id, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception)
                    {
                        // The repository persists a controlled code. Exception details can contain personal data.
                        logger.LogError("Privacy deletion {RequestId} requires attention: the processor could not record progress.", id);
                    }
                }
                logger.LogInformation("Privacy deletion poll completed.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogError("Could not poll privacy deletion requests; polling will retry."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
