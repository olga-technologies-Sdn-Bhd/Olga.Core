using Npgsql;

namespace Olga.Core.Infrastructure;

// Content processors hold this session lock across blob IO and their own EF transactions.
// Deletion uses the same session-lock key and skips a member being processed.
public sealed class MemberProcessingLock : IAsyncDisposable
{
    private readonly NpgsqlConnection connection;
    private readonly string memberId;
    private MemberProcessingLock(NpgsqlConnection connection, string memberId)
    {
        this.connection = connection;
        this.memberId = memberId;
    }

    public static async Task<MemberProcessingLock> AcquireAsync(NpgsqlDataSource source, string memberId, CancellationToken ct)
    {
        var connection = await source.OpenConnectionAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@member_id, 0))", connection);
            command.Parameters.AddWithValue("member_id", memberId);
            await command.ExecuteNonQueryAsync(ct);
            return new(connection, memberId);
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(@member_id, 0))", connection);
            command.Parameters.AddWithValue("member_id", memberId);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        finally { await connection.DisposeAsync(); }
    }
}
