using System.Security.Claims;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record ErrorGroup(string Service, string Severity, string Issue, string Component,
    long Count, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, string? CorrelationId);
public sealed record ErrorSnapshot(string Environment, DateTimeOffset From, DateTimeOffset To,
    IReadOnlyList<ErrorGroup> Groups, IReadOnlyDictionary<string, DateTimeOffset> LastActivity);

public interface IErrorMonitorRepository
{
    Task<ErrorSnapshot> QueryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

public sealed class ErrorMonitorService(IErrorMonitorRepository repository)
{
    public Task<ErrorSnapshot> ReadAsync(ClaimsPrincipal user, int? minutes, DateTimeOffset? from,
        DateTimeOffset? to, CancellationToken ct)
    {
        if (!user.HasClaim("roles", "Olga.PlatformAdmin"))
            throw new DomainException("ADMIN_PLATFORM_ROLE_REQUIRED", 403);

        var now = DateTimeOffset.UtcNow;
        if (from is null && to is null)
        {
            var duration = minutes ?? 30;
            if (duration is not (30 or 60 or 360 or 1440 or 10080))
                throw new DomainException("ERROR_MONITOR_RANGE_INVALID");
            return repository.QueryAsync(now.AddMinutes(-duration), now, ct);
        }
        if (minutes is not null || from is null || to is null || from >= to ||
            to > now || to - from > TimeSpan.FromDays(7) || from < now.AddDays(-30))
            throw new DomainException("ERROR_MONITOR_RANGE_INVALID");
        return repository.QueryAsync(from.Value.ToUniversalTime(), to.Value.ToUniversalTime(), ct);
    }
}
