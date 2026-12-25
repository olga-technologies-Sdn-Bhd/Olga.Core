using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Application;
using Olga.Core.Domain;
namespace Olga.Core.Infrastructure;

public sealed class MemberSessionRepository(CoreDbContext db) : IMemberSessionRepository
{
    public async Task CreateAsync(string sessionId, string memberId, string provider, string tokenHash, DateTimeOffset expiresAt, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var transaction = await connection.BeginAuditedTransactionAsync(ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO iam.auth_session(session_id,member_id,identity_provider,token_hash,expires_at)
                SELECT @session_id,member_id,@provider,@token_hash,@expires_at FROM iam.member
                WHERE member_id=@member_id AND status='ACTIVE' AND deleted_at IS NULL
                ON CONFLICT (session_id) DO UPDATE SET token_hash=EXCLUDED.token_hash
                WHERE iam.auth_session.token_hash=EXCLUDED.token_hash AND iam.auth_session.member_id=EXCLUDED.member_id
                  AND iam.auth_session.revoked_at IS NULL AND iam.auth_session.expires_at > now()
                """, connection, transaction);
            command.Parameters.AddWithValue("session_id", NpgsqlDbType.Varchar, sessionId);
            command.Parameters.AddWithValue("member_id", NpgsqlDbType.Varchar, memberId);
            command.Parameters.AddWithValue("provider", NpgsqlDbType.Varchar, provider);
            command.Parameters.AddWithValue("token_hash", NpgsqlDbType.Char, tokenHash);
            command.Parameters.AddWithValue("expires_at", NpgsqlDbType.TimestampTz, expiresAt);
            if (await command.ExecuteNonQueryAsync(ct) != 1) throw new DomainException("MEMBER_NOT_ACTIVE", 403);
            await transaction.CommitAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
    public async Task<MemberSessionIdentity?> FindAsync(string tokenHash, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null; // No unauthenticated local fallback.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand("SELECT session_id,member_id FROM iam.resolve_member_session(@token_hash)", (NpgsqlConnection)db.Database.GetDbConnection());
            command.Parameters.AddWithValue("token_hash", NpgsqlDbType.Text, tokenHash);
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? new(reader.GetString(0), reader.GetString(1)) : null;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
    public async Task RevokeAsync(string memberId, string sessionId, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var transaction = await connection.BeginAuditedTransactionAsync(ct);
            await using var command = new NpgsqlCommand("""
                UPDATE iam.auth_session SET revoked_at=CURRENT_TIMESTAMP,revocation_reason='SIGNED_OUT'
                WHERE member_id=@member_id AND session_id=@session_id AND revoked_at IS NULL
                """, connection, transaction);
            command.Parameters.AddWithValue("member_id", NpgsqlDbType.Varchar, memberId);
            command.Parameters.AddWithValue("session_id", NpgsqlDbType.Varchar, sessionId);
            await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
