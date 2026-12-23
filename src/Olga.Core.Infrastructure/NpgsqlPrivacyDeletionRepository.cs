using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Application;

namespace Olga.Core.Infrastructure;

public sealed class NpgsqlPrivacyDeletionRepository(NpgsqlDataSource dataSource, IPrivacyDeletionDirectory directory,
    ILogger<NpgsqlPrivacyDeletionRepository>? logger = null, IOptions<PrivacyDeletionOptions>? options = null) : IPrivacyDeletionRepository
{
    public async Task<IReadOnlyList<string>> FindPendingAsync(int limit, CancellationToken ct)
    {
        await FlagStuckAsync(ct);
        await using var command = dataSource.CreateCommand("""
            SELECT r.privacy_request_id FROM consent.privacy_request r
            WHERE r.request_type = 'DELETE' AND r.status IN ('VERIFIED', 'PROCESSING')
              AND (NOT EXISTS (SELECT 1 FROM consent.privacy_request_task t WHERE t.privacy_request_id = r.privacy_request_id)
                OR EXISTS (SELECT 1 FROM consent.privacy_request_task t WHERE t.privacy_request_id = r.privacy_request_id
                    AND t.status NOT IN ('COMPLETED', 'EXEMPTED') AND (t.next_attempt_at IS NULL OR t.next_attempt_at <= CURRENT_TIMESTAMP))
                OR NOT EXISTS (SELECT 1 FROM consent.privacy_request_task t WHERE t.privacy_request_id = r.privacy_request_id
                    AND t.status NOT IN ('COMPLETED', 'EXEMPTED')))
            ORDER BY r.updated_at, r.privacy_request_id LIMIT @limit
            """);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 100));
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
        return ids;
    }

    public async Task ProcessAsync(string requestId,
        Func<string, IReadOnlyList<DeletionBlob>, CancellationToken, Task> deleteBlobs, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var requestKey = "privacy-delete:" + requestId;
        if (!await TryLockAsync(connection, requestKey, ct)) return;
        string? memberId = null;
        var memberLocked = false;
        try
        {
            await using (var read = Command(connection, null, """
                SELECT member_id FROM consent.privacy_request WHERE privacy_request_id = @request_id
                    AND request_type = 'DELETE' AND status IN ('VERIFIED', 'PROCESSING')
                """, requestId))
                memberId = await read.ExecuteScalarAsync(ct) as string;
            if (memberId is null) return;
            memberLocked = await TryLockAsync(connection, memberId, ct);
            if (!memberLocked) return;

            // Session locks serialize replicas/content writers; no transaction is open during blob IO.
            if (!await PrepareAsync(connection, requestId, memberId, ct)) return;
            foreach (var domain in PrivacyDeletionEvidence.Domains)
            {
                if (!await BeginAttemptAsync(connection, requestId, memberId, domain, ct)) continue;
                try
                {
                    if (domain == "IAM") await directory.DeleteAsync(memberId, ct);
                    if (domain == "STORAGE")
                    {
                        var blobs = new List<DeletionBlob>();
                        await using (var command = Command(connection, null, """
                            SELECT DISTINCT container_name, blob_path FROM consent.privacy_deletion_asset
                            WHERE privacy_request_id = @request_id
                            """, requestId, memberId))
                        await using (var reader = await command.ExecuteReaderAsync(ct))
                            while (await reader.ReadAsync(ct)) blobs.Add(new(reader.GetString(0), reader.GetString(1)));
                        await deleteBlobs(memberId, blobs, ct);
                    }
                    await using var transaction = await BeginTransactionAsync(connection, ct);
                    if (domain == "ANALYTICS")
                    {
                        // Older installations left coverage unset even after all legacy events were cleared.
                        await using var coverage = Command(connection, transaction, """
                            SELECT legacy_verified_at IS NOT NULL OR NOT EXISTS (
                                SELECT 1 FROM analytics.product_event e
                                WHERE e.member_pseudonym IS NOT NULL AND NOT EXISTS (
                                    SELECT 1 FROM analytics.member_pseudonym p
                                    WHERE p.community_id = e.community_id AND p.member_pseudonym = e.member_pseudonym))
                            FROM analytics.member_privacy_state WHERE member_id = @member_id FOR UPDATE
                            """, requestId, memberId);
                        if (await coverage.ExecuteScalarAsync(ct) is not true)
                            throw new InvalidOperationException("PRIVACY_ANALYTICS_MAPPING_REQUIRED");
                    }
                    await ExecuteAsync(connection, transaction, PrivacyDeletionSql.ForDomain(domain), requestId, memberId, ct);
                    await using var evidence = Command(connection, transaction, """
                        UPDATE consent.privacy_request_task SET status = 'COMPLETED', evidence_code = CASE WHEN @domain = 'IAM' THEN 'CORE_DELETE_V3' ELSE 'CORE_DELETE_V2' END,
                            completed_at = CURRENT_TIMESTAMP, last_error_code = NULL, next_attempt_at = NULL, updated_at = CURRENT_TIMESTAMP
                        WHERE privacy_request_id = @request_id AND domain_code = @domain AND action_type = 'DELETE';
                        UPDATE consent.privacy_request SET updated_at = CURRENT_TIMESTAMP WHERE privacy_request_id = @request_id;
                        """, requestId, memberId, domain);
                    await evidence.ExecuteNonQueryAsync(ct);
                    await transaction.CommitAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    await RecordFailureAsync(connection, requestId, memberId, domain, ErrorCode(error), ct,
                        (error as PrivacyDeletionRetryException)?.RetryAfter);
                    // Unrelated domains can still finish. Dependencies fail safely and resume on the next pass.
                }
            }
            await CompleteAsync(connection, requestId, memberId, ct);
        }
        finally
        {
            try { if (memberLocked) await UnlockAsync(connection, memberId!); }
            finally { await UnlockAsync(connection, requestKey); }
        }
    }

    private static async Task<bool> PrepareAsync(NpgsqlConnection connection, string requestId, string memberId, CancellationToken ct)
    {
        await using var transaction = await BeginTransactionAsync(connection, ct);
        bool prepared;
        await using (var read = Command(connection, transaction, """
            SELECT deletion_prepared_at IS NOT NULL FROM consent.privacy_request
            WHERE privacy_request_id = @request_id AND status IN ('VERIFIED', 'PROCESSING') FOR UPDATE
            """, requestId, memberId))
        {
            if (await read.ExecuteScalarAsync(ct) is not bool value) return false;
            prepared = value;
        }
        await ExecuteAsync(connection, transaction, """
            UPDATE consent.privacy_request SET status = 'PROCESSING', verified_at = COALESCE(verified_at, CURRENT_TIMESTAMP),
                updated_at = CURRENT_TIMESTAMP WHERE privacy_request_id = @request_id;
            UPDATE iam.member SET deleted_at = COALESCE(deleted_at, CURRENT_TIMESTAMP), status = 'DELETED', updated_at = CURRENT_TIMESTAMP
            WHERE member_id = @member_id;
            """, requestId, memberId, ct);
        if (!prepared)
        {
            await ExecuteAsync(connection, transaction, PrivacyDeletionSql.PrepareManifest, requestId, memberId, ct);
            await ExecuteAsync(connection, transaction, """
                UPDATE consent.privacy_request SET deletion_prepared_at = CURRENT_TIMESTAMP WHERE privacy_request_id = @request_id
                """, requestId, memberId, ct);
        }
        foreach (var domain in PrivacyDeletionEvidence.Domains)
        {
            await using var command = Command(connection, transaction, """
                INSERT INTO consent.privacy_request_task (privacy_request_id, domain_code, action_type)
                VALUES (@request_id, @domain, 'DELETE') ON CONFLICT (privacy_request_id, domain_code, action_type) DO NOTHING
                """, requestId, memberId, domain);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }

    private static async Task<bool> BeginAttemptAsync(NpgsqlConnection connection, string requestId, string memberId, string domain, CancellationToken ct)
    {
        await using var transaction = await BeginTransactionAsync(connection, ct);
        await using var command = Command(connection, transaction, """
            UPDATE consent.privacy_request_task SET status = 'RUNNING',
                attempt_count = LEAST(attempt_count::int + 1, 32767), started_at = COALESCE(started_at, CURRENT_TIMESTAMP),
                completed_at = NULL, evidence_code = NULL, last_error_code = NULL, next_attempt_at = NULL, updated_at = CURRENT_TIMESTAMP
            WHERE privacy_request_id = @request_id AND domain_code = @domain AND action_type = 'DELETE'
              AND (next_attempt_at IS NULL OR next_attempt_at <= CURRENT_TIMESTAMP)
              AND NOT COALESCE((status = 'COMPLETED' AND completed_at IS NOT NULL
                AND ((domain_code = 'IAM' AND evidence_code = 'CORE_DELETE_V3' OR domain_code <> 'IAM' AND evidence_code IN ('CORE_DELETE_V1', 'CORE_DELETE_V2'))
                    OR domain_code = 'ANALYTICS' AND evidence_code = 'EXTERNAL_ANALYTICS_ERASURE_VERIFIED')), false)
            RETURNING privacy_request_task_id
            """, requestId, memberId, domain);
        var started = await command.ExecuteScalarAsync(ct) is not null;
        await transaction.CommitAsync(ct);
        return started;
    }

    private async Task RecordFailureAsync(NpgsqlConnection connection, string requestId, string memberId, string domain, string code, CancellationToken ct, TimeSpan? retryAfter = null)
    {
        await using var transaction = await BeginTransactionAsync(connection, ct);
        await using var failed = Command(connection, transaction, """
            UPDATE consent.privacy_request_task SET status = 'FAILED', last_error_code = @error_code,
                next_attempt_at = CURRENT_TIMESTAMP + make_interval(secs => @retry_seconds), updated_at = CURRENT_TIMESTAMP
            WHERE privacy_request_id = @request_id AND domain_code = @domain AND action_type = 'DELETE';
            SELECT EXISTS (SELECT 1 FROM consent.privacy_request r JOIN consent.privacy_request_task t USING (privacy_request_id)
                WHERE r.privacy_request_id = @request_id AND t.domain_code = @domain AND t.action_type = 'DELETE'
                  AND (t.attempt_count >= 3 OR r.due_at <= CURRENT_TIMESTAMP OR r.created_at <= CURRENT_TIMESTAMP - interval '1 day'));
            """, requestId, memberId, domain);
        failed.Parameters.AddWithValue("error_code", code);
        failed.Parameters.AddWithValue("retry_seconds", Math.Clamp(retryAfter?.TotalSeconds ?? 300, 300, 86400));
        // Read the final SELECT explicitly: ExecuteScalar on a multi-statement command also skips non-row results.
        var needsAttention = await failed.ExecuteScalarAsync(ct) is true
            || code is "PRIVACY_ANALYTICS_MAPPING_REQUIRED" or "PRIVACY_DELETE_SCHEMA_MISMATCH" or "PRIVACY_DELETE_PERMISSION_DENIED"
                or "PRIVACY_ENTRA_MAPPING_REQUIRED" or "PRIVACY_ENTRA_CONFIGURATION_REQUIRED" or "PRIVACY_ENTRA_TENANT_MISMATCH"
                or "PRIVACY_ENTRA_PERMISSION_DENIED" or "PRIVACY_ENTRA_AUTHENTICATION_FAILED";
        var alerted = needsAttention && await AttentionAsync(connection, transaction, requestId, memberId, domain, code, ct);
        await transaction.CommitAsync(ct);
        if (needsAttention || alerted) logger?.LogError("Privacy deletion {RequestId} requires attention in {Domain}: {ErrorCode}.", requestId, domain, code);
    }

    private async Task CompleteAsync(NpgsqlConnection connection, string requestId, string memberId, CancellationToken ct)
    {
        await using var transaction = await BeginTransactionAsync(connection, ct);
        var tasks = new List<Olga.Core.Domain.PrivacyRequestTask>();
        await using (var command = Command(connection, transaction, """
            SELECT domain_code, action_type, status, evidence_code, completed_at FROM consent.privacy_request_task
            WHERE privacy_request_id = @request_id FOR UPDATE
            """, requestId, memberId))
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) tasks.Add(new()
            {
                DomainCode = reader.GetString(0), ActionType = reader.GetString(1), Status = reader.GetString(2),
                EvidenceCode = reader.IsDBNull(3) ? null : reader.GetString(3),
                CompletedAt = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4)
            });
        if (!PrivacyDeletionEvidence.IsComplete(tasks)) return;
        if (tasks.Any(x => x.Status is not ("COMPLETED" or "EXEMPTED") || x.CompletedAt is null || string.IsNullOrWhiteSpace(x.EvidenceCode)))
        {
            await AttentionAsync(connection, transaction, requestId, memberId, "WORKFLOW", "PRIVACY_LEGACY_TASK_PENDING", ct);
            await transaction.CommitAsync(ct);
            logger?.LogError("Privacy deletion {RequestId} requires attention for legacy tasks.", requestId);
            return;
        }
        await using (var request = Command(connection, transaction, """
            UPDATE consent.privacy_request SET status = 'COMPLETED', completed_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
            WHERE privacy_request_id = @request_id AND status = 'PROCESSING' RETURNING privacy_request_id
            """, requestId, memberId))
            if (await request.ExecuteScalarAsync(ct) is null) return;
        await ExecuteAsync(connection, transaction, """
            INSERT INTO ops.sync_change (community_id, member_scope_id, resource_type, resource_id, change_type, payload_json, expires_at)
            SELECT community_id, member_id, 'PRIVACY_REQUEST', privacy_request_id, 'UPSERT',
                jsonb_build_object('privacy_request_id', privacy_request_id, 'request_type', request_type, 'status', status),
                CURRENT_TIMESTAMP + interval '30 days' FROM consent.privacy_request WHERE privacy_request_id = @request_id;
            INSERT INTO ops.outbox_event (outbox_event_id, aggregate_type, aggregate_id, event_type, payload_json)
            VALUES (@event_id, 'PRIVACY_REQUEST', @request_id, 'PrivacyRequestCompleted.v1',
                jsonb_build_object('privacy_request_id', @request_id, 'member_id', @member_id, 'request_type', 'DELETE'));
            DELETE FROM consent.privacy_deletion_asset WHERE privacy_request_id = @request_id;
            DELETE FROM consent.privacy_deletion_resource WHERE privacy_request_id = @request_id;
            """, requestId, memberId, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<bool> AttentionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string requestId, string memberId, string domain, string code, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, """
            WITH flagged AS (
                UPDATE consent.privacy_request SET attention_required_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
                WHERE privacy_request_id = @request_id AND status = 'PROCESSING' AND attention_required_at IS NULL
                RETURNING community_id
            ) INSERT INTO ops.outbox_event (outbox_event_id, aggregate_type, aggregate_id, event_type, payload_json)
            SELECT @event_id, 'PRIVACY_REQUEST', @request_id, 'PrivacyDeletionAttentionRequired.v1',
                jsonb_build_object('privacy_request_id', @request_id, 'community_id', community_id, 'domain_code', @domain, 'error_code', @error_code)
            FROM flagged
            """, requestId, memberId, domain);
        command.Parameters.AddWithValue("event_id", NpgsqlDbType.Varchar, Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("error_code", NpgsqlDbType.Varchar, code);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    private async Task FlagStuckAsync(CancellationToken ct)
    {
        var settings = options?.Value ?? new PrivacyDeletionOptions();
        await using var command = dataSource.CreateCommand("""
            WITH flagged AS (
                UPDATE consent.privacy_request SET attention_required_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP
                WHERE request_type = 'DELETE' AND status IN ('VERIFIED', 'PROCESSING') AND attention_required_at IS NULL
                  AND (COALESCE(verified_at, created_at) <= CURRENT_TIMESTAMP - make_interval(mins => @stuck)
                       OR due_at <= CURRENT_TIMESTAMP)
                RETURNING privacy_request_id, community_id
            ), alerts AS (
                INSERT INTO ops.outbox_event (outbox_event_id, aggregate_type, aggregate_id, event_type, payload_json)
                SELECT replace(gen_random_uuid()::text, '-', ''), 'PRIVACY_REQUEST', privacy_request_id,
                    'PrivacyDeletionAttentionRequired.v1', jsonb_build_object('privacy_request_id', privacy_request_id,
                    'community_id', community_id, 'domain_code', 'WORKFLOW', 'error_code', 'PRIVACY_DELETE_STUCK') FROM flagged
            )
            SELECT count(*), count(*) FILTER (WHERE attention_required_at IS NOT NULL),
                count(*) FILTER (WHERE COALESCE(verified_at, created_at) <= CURRENT_TIMESTAMP - make_interval(mins => @target))
            FROM consent.privacy_request WHERE request_type = 'DELETE' AND status IN ('VERIFIED', 'PROCESSING')
            """);
        command.Parameters.AddWithValue("stuck", settings.StuckAfterMinutes);
        command.Parameters.AddWithValue("target", settings.CleanupTargetMinutes);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        if (reader.GetInt64(1) > 0) logger?.LogError("Privacy deletion requires attention for {Count} requests.", reader.GetInt64(1));
        else if (reader.GetInt64(2) > 0) logger?.LogWarning("Privacy deletion cleanup target missed for {Count} requests.", reader.GetInt64(2));
    }

    private static string ErrorCode(Exception error) => error switch
    {
        PrivacyDeletionRetryException failure => failure.Code,
        InvalidOperationException { Message: "PRIVACY_ANALYTICS_MAPPING_REQUIRED" } => "PRIVACY_ANALYTICS_MAPPING_REQUIRED",
        PostgresException { SqlState: "42P01" or "42703" } => "PRIVACY_DELETE_SCHEMA_MISMATCH",
        PostgresException { SqlState: "42501" } => "PRIVACY_DELETE_PERMISSION_DENIED",
        PostgresException { SqlState: "23503" or "23514" } => "PRIVACY_DELETE_CONSTRAINT_FAILED",
        InvalidOperationException { Message: "PRIVACY_STORAGE_CONTAINER_NOT_ALLOWED" } => "PRIVACY_STORAGE_CONTAINER_NOT_ALLOWED",
        _ => "PRIVACY_DELETE_FAILED"
    };

    private static async Task<NpgsqlTransaction> BeginTransactionAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand("SELECT set_config('olga.actor_id', 'privacy-deletion-worker', true)", connection, transaction);
            await command.ExecuteNonQueryAsync(ct);
            return transaction;
        }
        catch { await transaction.DisposeAsync(); throw; }
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, string key, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
        command.Parameters.AddWithValue("key", key);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private static async Task UnlockAsync(NpgsqlConnection connection, string key)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(@key, 0))", connection);
        command.Parameters.AddWithValue("key", key);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        string requestId, string? memberId = null, string? domain = null)
    {
        var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
        command.Parameters.AddWithValue("request_id", NpgsqlDbType.Varchar, requestId);
        if (memberId is not null) command.Parameters.AddWithValue("member_id", NpgsqlDbType.Varchar, memberId);
        if (domain is not null) command.Parameters.AddWithValue("domain", NpgsqlDbType.Varchar, domain);
        return command;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        string requestId, string memberId, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, sql, requestId, memberId);
        command.Parameters.AddWithValue("event_id", NpgsqlDbType.Varchar, Guid.NewGuid().ToString("N"));
        await command.ExecuteNonQueryAsync(ct);
    }
}
