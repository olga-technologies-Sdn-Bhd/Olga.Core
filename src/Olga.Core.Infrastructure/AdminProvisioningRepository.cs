using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class AdminProvisioningRepository(CoreDbContext db) : IAdminProvisioningRepository
{
    public async Task GrantCommunityAdminAsync(string tenantId, AdminDirectoryAccount account, string communityId,
        string actorId, string correlationId, CancellationToken ct)
    {
        var subjectHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(account.ObjectId.ToString("D"))));
        var lockKey = $"admin-principal:{tenantId}:{subjectHash}";
        if (db.Database.CurrentTransaction is not null)
        {
            await WriteGrantAsync(acceptAllChangesOnSuccess: true);
            return;
        }

        // Lock per target identity so simultaneous requests cannot create duplicate active grants.
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await WriteGrantAsync(acceptAllChangesOnSuccess: false);
            await transaction.CommitAsync(ct);
        }, ct);

        async Task WriteGrantAsync(bool acceptAllChangesOnSuccess)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
            if (!await db.Set<Community>().AnyAsync(x => x.CommunityId == communityId && x.Status == "ACTIVE", ct))
                throw new DomainException("COMMUNITY_NOT_FOUND", 404);

            // The conflict target also coordinates principal creation with the bootstrap SQL.
            var newId = $"adm_{Guid.NewGuid():N}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO iam.admin_principal
                    (admin_principal_id, identity_provider, provider_tenant_id, provider_subject_hash, display_name, status)
                VALUES ({newId}, 'ENTRA', {tenantId}, {subjectHash}, {account.DisplayName}, 'ACTIVE')
                ON CONFLICT (identity_provider, provider_tenant_id, provider_subject_hash) DO NOTHING
                """, ct);
            var principal = (await db.AdminPrincipals.FromSqlInterpolated($"""
                SELECT * FROM iam.admin_principal
                WHERE identity_provider = 'ENTRA' AND provider_tenant_id = {tenantId}
                    AND provider_subject_hash = {subjectHash}
                FOR UPDATE
                """).AsNoTracking().ToListAsync(ct)).Single();
            if (principal.Status != "ACTIVE") throw new DomainException("ADMIN_TARGET_PRINCIPAL_INACTIVE", 409);

            var now = DateTimeOffset.UtcNow;
            const string role = "Olga.CommunityAdmin";
            if (!await db.AdminCommunityAccessRows.AnyAsync(x => x.AdminPrincipalId == principal.AdminPrincipalId
                && x.CommunityId == communityId && x.RoleCode == role && x.Status == "ACTIVE"
                && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now), ct))
            {
                db.AdminCommunityAccessRows.Add(new AdminCommunityAccess
                {
                    AdminPrincipalId = principal.AdminPrincipalId,
                    CommunityId = communityId,
                    RoleCode = role,
                    Status = "ACTIVE",
                    GrantedAt = now
                });
                db.AuditEvents.Add(new AuditEvent
                {
                    ActorId = actorId,
                    CommunityId = communityId,
                    Action = "ADMIN_COMMUNITY_ACCESS_GRANT",
                    ResourceType = "ADMIN_PRINCIPAL",
                    ResourceId = principal.AdminPrincipalId,
                    CorrelationId = correlationId,
                    OccurredAt = now
                });
                await db.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
            }
        }
    }
}
