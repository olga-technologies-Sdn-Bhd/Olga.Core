using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Infrastructure;

namespace Olga.Core.Worker;

public sealed class EventCompletionWorker(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<EventCompletionWorker> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await CompleteBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Could not complete the current batch of ended events.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CompleteBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var events = scope.ServiceProvider.GetRequiredService<AdminEventService>();
        var now = clock.GetUtcNow();
        var batch = await db.EventRecords.AsNoTracking()
            .Where(row => (row.Status == "PUBLISHED" || row.Status == "ACTIVE") && row.EndsAt <= now)
            .OrderBy(row => row.EndsAt).ThenBy(row => row.EventId)
            .Select(row => new { row.CommunityId, row.EventId })
            .Take(BatchSize).ToListAsync(ct);

        foreach (var row in batch)
        {
            db.ChangeTracker.Clear();
            await events.CompleteDueEventAsync(row.CommunityId, row.EventId, now, ct);
        }
    }
}
