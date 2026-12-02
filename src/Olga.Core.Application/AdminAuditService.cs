using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminAuditService
{
    Task AppendAsync(string actorId, string? communityId, string action, string? resourceType, string? resourceId, string correlationId, CancellationToken ct, string outcome = "SUCCESS");
}

public sealed class AdminAuditService(ICoreStore store) : IAdminAuditService
{
    public async Task AppendAsync(string actorId, string? communityId, string action, string? resourceType, string? resourceId, string correlationId, CancellationToken ct, string outcome = "SUCCESS")
    {
        store.Add(new AuditEvent
        {
            ActorId = actorId,
            CommunityId = communityId,
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            CorrelationId = correlationId,
            Outcome = outcome
        });
        await store.SaveAsync(ct);
    }
}
