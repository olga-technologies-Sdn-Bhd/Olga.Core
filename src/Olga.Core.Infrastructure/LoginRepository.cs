using Npgsql;
using NpgsqlTypes;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class LoginRepository(NpgsqlDataSource source) : ILoginRepository
{
    public async Task SaveAsync(string memberId, string hash, string proofHash, byte[] ciphertext, DateTimeOffset expires, CancellationToken ct)
    {
        await using var prune = source.CreateCommand("""
            DELETE FROM iam.auth_confirmation WHERE auth_confirmation_id IN
                (SELECT auth_confirmation_id FROM iam.auth_confirmation WHERE expires_at <= now() ORDER BY expires_at LIMIT 100)
            """);
        await prune.ExecuteNonQueryAsync(ct);
        await using var cmd = source.CreateCommand("""
            INSERT INTO iam.auth_confirmation(member_id, ticket_hash, proof_hash, identity_ciphertext, expires_at)
            VALUES (@member,@ticket,@proof,@payload,@expires)
            ON CONFLICT (proof_hash) DO UPDATE SET proof_hash = EXCLUDED.proof_hash
            WHERE iam.auth_confirmation.ticket_hash = EXCLUDED.ticket_hash
              AND iam.auth_confirmation.completion_hash IS NULL AND iam.auth_confirmation.expires_at > now()
            """);
        cmd.Parameters.AddWithValue("member", NpgsqlDbType.Varchar, memberId);
        cmd.Parameters.AddWithValue("ticket", NpgsqlDbType.Char, hash);
        cmd.Parameters.AddWithValue("proof", NpgsqlDbType.Char, proofHash);
        cmd.Parameters.AddWithValue("payload", NpgsqlDbType.Bytea, ciphertext);
        cmd.Parameters.AddWithValue("expires", NpgsqlDbType.TimestampTz, expires);
        try
        {
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new DomainException("VERIFICATION_EXPIRED", 403);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainException("VERIFICATION_EXPIRED", 403);
        }
    }

    public async Task<LoginRow> GetAsync(string hash, string? operation, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand(operation is null ? """
            SELECT identity_ciphertext, expires_at FROM iam.auth_confirmation
            WHERE ticket_hash=@ticket AND completion_hash IS NULL AND expires_at > now()
            """ : """
            UPDATE iam.auth_confirmation SET completion_hash=@operation
            WHERE ticket_hash=@ticket AND (completion_hash IS NULL OR completion_hash=@operation) AND expires_at > now()
            RETURNING identity_ciphertext, expires_at
            """);
        cmd.Parameters.AddWithValue("ticket", NpgsqlDbType.Char, hash);
        if (operation is not null) cmd.Parameters.AddWithValue("operation", NpgsqlDbType.Char, operation);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new DomainException("VERIFICATION_EXPIRED", 403);
        return new(reader.GetFieldValue<byte[]>(0), reader.GetFieldValue<DateTimeOffset>(1));
    }
}
