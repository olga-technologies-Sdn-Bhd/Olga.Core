using Npgsql;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class NpgsqlMemberEntraIdentityRepository(NpgsqlDataSource source) : IMemberEntraIdentityRepository
{
    public async Task BindAsync(string memberId, string emailHash, Guid tenantId, Guid objectId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty || objectId == Guid.Empty) throw new DomainException("ENTRA_IDENTITY_REQUIRED", 403);
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Serialize with the deletion worker before adding or changing a directory target.
        await using var command = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(hashtextextended(@member, 0)),
                pg_advisory_xact_lock(hashtextextended(@tenant::text || ':' || @object::text, 0));
            INSERT INTO iam.member_entra_account (member_id, email_hash, tenant_id, object_id)
            SELECT @member, @hash, @tenant, @object
            WHERE EXISTS (SELECT 1 FROM iam.member_identity i JOIN iam.member m USING (member_id)
                WHERE i.member_id = @member AND i.provider = 'EMAIL' AND i.provider_subject_hash = @hash
                  AND i.status = 'ACTIVE' AND m.deleted_at IS NULL)
              AND NOT EXISTS (SELECT 1 FROM iam.member_entra_account other WHERE other.tenant_id = @tenant
                  AND other.object_id = @object AND other.member_id <> @member)
            ON CONFLICT (member_id, email_hash, tenant_id, object_id) DO UPDATE SET email_hash = EXCLUDED.email_hash
            RETURNING member_entra_account_id
            """, connection, transaction);
        command.Parameters.AddWithValue("member", memberId);
        command.Parameters.AddWithValue("hash", emailHash);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("object", objectId);
        // Skip the advisory-lock result set.
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            await reader.NextResultAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new DomainException("ENTRA_IDENTITY_BINDING_FAILED", 409);
        }
        await transaction.CommitAsync(ct);
    }
}
