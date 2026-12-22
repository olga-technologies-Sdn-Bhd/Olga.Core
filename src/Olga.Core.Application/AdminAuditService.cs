using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminAuditService
{
    Task AppendAsync(string actorId, string? communityId, string action, string? resourceType, string? resourceId, string correlationId, CancellationToken ct, string outcome = "SUCCESS", string? reason = null);
}

public sealed class AdminAuditService(ICoreStore store) : IAdminAuditService
{
    public async Task AppendAsync(string actorId, string? communityId, string action, string? resourceType, string? resourceId, string correlationId, CancellationToken ct, string outcome = "SUCCESS", string? reason = null)
    {
        using var actor = CurrentActor.Use(actorId);
        store.Add(new AuditEvent
        {
            ActorId = actorId,
            CommunityId = communityId,
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            CorrelationId = correlationId,
            Outcome = outcome,
            MetadataJson = reason is null ? null : System.Text.Json.JsonSerializer.Serialize(new { reason })
        });
        await store.SaveAsync(ct);
    }
}
