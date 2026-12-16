using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class CommunityAdminRepository(CoreDbContext db) : ICommunityAdminRepository
{
    private const string Scope = "admin_community_create";
    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    public async Task<Community> UpdateAsync(string communityId, string name, string locale, string? ifMatch, CancellationToken ct)
    {
        var row = await db.Communities.SingleOrDefaultAsync(x => x.CommunityId == communityId && x.Status == "ACTIVE", ct)
            ?? throw new DomainException("COMMUNITY_NOT_FOUND", 404);
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (ifMatch != FormattableString.Invariant($"\"{row.RowVersion}\""))
            throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
        row.Name = name;
        row.DefaultLocale = locale;
        await db.SaveChangesAsync(ct);
        return row;
    }

    public async Task<Community> CreateAsync(Community community, string actorId, string key, string requestHash,
        string correlationId, CancellationToken ct)
    {
        if (!db.Database.IsRelational())
        {
            await InMemoryGate.WaitAsync(ct);
            try { return await CreateOnceAsync(community, actorId, key, requestHash, correlationId, ct); }
            finally { InMemoryGate.Release(); }
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async retryToken =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(retryToken);
            var lockKey = $"{Scope}:{actorId}:{key}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", retryToken);
            var result = await CreateOnceAsync(community, actorId, key, requestHash, correlationId, retryToken);
            await transaction.CommitAsync(retryToken);
            return result;
        }, ct);
    }

    private async Task<Community> CreateOnceAsync(Community community, string actorId, string key, string requestHash,
        string correlationId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var replay = await db.IdempotencyRecords.SingleOrDefaultAsync(x =>
            x.Scope == Scope && x.ActorId == actorId && x.IdempotencyKey == key, ct);
        if (replay is not null && replay.ExpiresAt > now)
        {
            if (replay.RequestHash != requestHash) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            var original = await db.Communities.AsNoTracking().SingleOrDefaultAsync(x => x.CommunityId == replay.ResponseRef, ct);
            return original ?? throw new DomainException("COMMUNITY_NOT_FOUND", 404);
        }

        if (db.Database.IsRelational())
        {
            // The unique community key arbitrates requests using different idempotency keys.
            // The audit event and replay record commit with the new community.
            var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO core.community (community_id, name, default_locale, status)
                VALUES ({community.CommunityId}, {community.Name}, {community.DefaultLocale}, {community.Status})
                ON CONFLICT (community_id) DO NOTHING
                """, ct);
            if (count != 1) throw new DomainException("COMMUNITY_ID_ALREADY_EXISTS", 409);
        }
        else
        {
            if (await db.Communities.AnyAsync(x => x.CommunityId == community.CommunityId, ct))
                throw new DomainException("COMMUNITY_ID_ALREADY_EXISTS", 409);
            db.Communities.Add(community);
        }

        if (replay is null)
        {
            replay = new IdempotencyRecord { Scope = Scope, ActorId = actorId, IdempotencyKey = key };
            db.IdempotencyRecords.Add(replay);
        }
        replay.RequestHash = requestHash;
        replay.StatusCode = 201;
        replay.ResponseRef = community.CommunityId;
        replay.CreatedAt = now;
        replay.ExpiresAt = now.AddHours(24);
        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            CommunityId = community.CommunityId,
            Action = "ADMIN_COMMUNITY_CREATE",
            ResourceType = "COMMUNITY",
            ResourceId = community.CommunityId,
            CorrelationId = correlationId,
            OccurredAt = now,
        });
        await db.SaveChangesAsync(ct);
        return community;
    }
}
