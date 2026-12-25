using Microsoft.EntityFrameworkCore;
using Npgsql;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;
using Olga.Core.Worker;

namespace Olga.Core.Tests;

public sealed class PrivacyDeletionTests
{
    [Fact]
    public async Task Replayed_image_job_for_deleted_member_does_not_recreate_blobs()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.MemberAccounts.Add(new MemberAccount { MemberId = "deleted", CommunityId = "olga", DeletedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var processor = new ProfileImageProcessor(db, new InMemoryProfileImageStorage(), new UnexpectedModeration());
        Assert.True(await processor.ProcessAsync(new ProfileImageUploaded("image", "deleted"), default));
        Assert.Empty(db.MemberProfileImages);
    }

    [Fact]
    public async Task Processing_deletion_cannot_be_rejected_or_completed_without_all_domain_evidence()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.MemberPrivacyRequests.Add(new PrivacyRequest { PrivacyRequestId = "request", MemberId = "member", RequestType = "DELETE", Status = "PROCESSING" });
        db.PrivacyRequestTasks.Add(new PrivacyRequestTask
        {
            PrivacyRequestId = "request", DomainCode = "IAM", ActionType = "DELETE", Status = "COMPLETED",
            EvidenceCode = "CORE_DELETE_V3", CompletedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var admin = new AdminService(db);
        Assert.False((await admin.GetPrivacyRequestAsync("olga", "request", default)).CanComplete);
        var reject = await Assert.ThrowsAsync<DomainException>(() => admin.SetPrivacyRequestStatusAsync("request", new("REJECTED"), default));
        Assert.Equal("PRIVACY_DELETION_ALREADY_STARTED", reject.Code);
        var complete = await Assert.ThrowsAsync<DomainException>(() => admin.SetPrivacyRequestStatusAsync("request", new("COMPLETED"), default));
        Assert.Equal("PRIVACY_COMPLETION_EVIDENCE_REQUIRED", complete.Code);
        foreach (var domain in PrivacyDeletionEvidence.Domains.Where(x => x != "IAM"))
            db.PrivacyRequestTasks.Add(new PrivacyRequestTask
            {
                PrivacyRequestId = "request", DomainCode = domain, ActionType = "DELETE", Status = "COMPLETED",
                EvidenceCode = "CORE_DELETE_V1", CompletedAt = DateTimeOffset.UtcNow
            });
        await db.SaveChangesAsync();
        var detail = await admin.GetPrivacyRequestAsync("olga", "request", default);
        Assert.True(detail.CanComplete);
        Assert.Equal(9, detail.Tasks!.Count);
    }

    [PostgreSqlFact]
    public async Task Existing_processing_request_retries_blob_failure_then_erases_and_completes_once()
    {
        // Requires a disposable database with migrations through 032. Completed evidence fixtures are retained.
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_TEST_POSTGRES")!);
        var memberId = "delete_test_" + Guid.NewGuid().ToString("N");
        var requestId = Guid.NewGuid().ToString("N");
        var assetId = Guid.NewGuid().ToString("N");
        var repository = new NpgsqlPrivacyDeletionRepository(source, new NoDirectoryAccount());
        try
        {
            await using (var seed = source.CreateCommand("""
                INSERT INTO iam.member (member_id, community_id, status) VALUES (@member, 'olga', 'ACTIVE'), (@peer, 'olga', 'ACTIVE');
                INSERT INTO core.member_profile (member_id, display_name) VALUES (@member, 'Erase my name');
                INSERT INTO social.connection_request (connection_request_id, sender_member_id, recipient_member_id, status, expires_at, responded_at)
                VALUES (@request, @member, @peer, 'ACCEPTED', CURRENT_TIMESTAMP + interval '1 hour', CURRENT_TIMESTAMP);
                INSERT INTO social.connection (connection_id, member_low_id, member_high_id, accepted_request_id)
                VALUES (@request, LEAST(@member, @peer), GREATEST(@member, @peer), @request);
                INSERT INTO chat.conversation (conversation_id, connection_id) VALUES (@request, @request);
                INSERT INTO chat.conversation_participant (conversation_id, member_id, muted_until)
                VALUES (@request, @member, CURRENT_TIMESTAMP + interval '1 hour'), (@request, @peer, NULL);
                INSERT INTO consent.privacy_request (privacy_request_id, member_id, community_id, request_type, status, created_at)
                VALUES (@request, @member, 'olga', 'DELETE', 'PROCESSING', CURRENT_TIMESTAMP - interval '90 days');
                -- Legacy coverage was unset before alias backfill.
                UPDATE analytics.member_privacy_state SET legacy_verified_at = NULL WHERE member_id = @member;
                INSERT INTO analytics.member_pseudonym (member_id, community_id, member_pseudonym, source_code)
                VALUES (@member, 'olga', @request || @request, 'TEST_KEY_V1'), (@peer, 'olga', @asset || @asset, 'TEST_KEY_V1');
                INSERT INTO analytics.product_event (product_event_id, event_name, member_pseudonym, community_id, occurred_at)
                VALUES (@request, 'DELETION_TEST', @request || @request, 'olga', CURRENT_TIMESTAMP),
                    (@asset, 'DELETION_TEST', @asset || @asset, 'olga', CURRENT_TIMESTAMP);
                INSERT INTO storage.file_asset (file_asset_id, community_id, owner_member_id, purpose_code,
                    container_name, blob_path, blob_path_hash, file_name, media_type, size_bytes, sha256)
                VALUES (@asset, 'olga', @member, 'CHAT_FILE', 'chat-files', @asset, @asset || @asset, 'secret.txt', 'text/plain', 1, repeat('0',64));
                """))
            {
                seed.Parameters.AddWithValue("member", memberId);
                seed.Parameters.AddWithValue("request", requestId);
                seed.Parameters.AddWithValue("asset", assetId);
                seed.Parameters.AddWithValue("peer", memberId + "_peer");
                await seed.ExecuteNonQueryAsync();
            }
            var pushes = new NpgsqlChatPushStore(source);
            Assert.True(await pushes.TryClaimDeliveryAsync(requestId, memberId, assetId, default));
            Assert.False(await pushes.TryClaimDeliveryAsync(requestId, memberId, assetId, default));
            Assert.True(await pushes.TryClaimDeliveryAsync(requestId, memberId + "_peer", assetId, default));
            Assert.Contains(requestId, await repository.FindPendingAsync(100, default));
            await repository.ProcessAsync(requestId, (_, _, _) => throw new IOException("simulated blob outage"), default);
            await using (var failed = source.CreateCommand("""
                SELECT r.status, t.status, t.last_error_code,
                    EXISTS (SELECT 1 FROM core.member_profile WHERE member_id = r.member_id), r.attention_required_at IS NOT NULL,
                    (SELECT count(*) FROM consent.privacy_request_task x WHERE x.privacy_request_id = r.privacy_request_id AND x.status = 'COMPLETED')
                FROM consent.privacy_request r JOIN consent.privacy_request_task t USING (privacy_request_id)
                WHERE r.privacy_request_id = @request AND t.domain_code = 'STORAGE'
                """))
            {
                failed.Parameters.AddWithValue("request", requestId);
                await using var reader = await failed.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("PROCESSING", reader.GetString(0));
                Assert.Equal("FAILED", reader.GetString(1));
                Assert.Equal("PRIVACY_DELETE_FAILED", reader.GetString(2));
                Assert.False(reader.GetBoolean(3)); // Independent domains already committed despite the storage outage.
                Assert.True(reader.GetBoolean(4)); // An overdue failure alerts immediately.
                Assert.Equal(8L, reader.GetInt64(5));
            }
            await using (var retry = source.CreateCommand("UPDATE consent.privacy_request_task SET next_attempt_at = CURRENT_TIMESTAMP WHERE privacy_request_id = @request AND status = 'FAILED'"))
            {
                retry.Parameters.AddWithValue("request", requestId);
                await retry.ExecuteNonQueryAsync();
            }
            var calls = 0;
            Task Delete(string member, IReadOnlyList<DeletionBlob> blobs, CancellationToken ct)
            {
                calls++;
                Assert.Equal(memberId, member);
                Assert.Equal(assetId, Assert.Single(blobs).BlobPath);
                return Task.CompletedTask;
            }
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = repository.ProcessAsync(requestId, async (member, blobs, ct) =>
            {
                await Delete(member, blobs, ct);
                entered.SetResult();
                await release.Task;
            }, default);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                // A second replica must skip the locked request without invoking blob deletion.
                await repository.ProcessAsync(requestId, (_, _, _) => throw new InvalidOperationException("duplicate worker"), default);
            }
            finally { release.TrySetResult(); }
            await first;
            await repository.ProcessAsync(requestId, Delete, default);
            Assert.Equal(1, calls);
            Assert.False(await pushes.TryClaimDeliveryAsync(assetId, memberId, assetId, default));
            await using var verify = source.CreateCommand("""
                SELECT r.status, r.completed_at IS NOT NULL,
                    (SELECT count(*) FROM consent.privacy_request_task t WHERE t.privacy_request_id = r.privacy_request_id
                        AND t.status = 'COMPLETED' AND t.evidence_code IS NOT NULL AND t.completed_at IS NOT NULL),
                    EXISTS (SELECT 1 FROM core.member_profile WHERE member_id = r.member_id),
                    (SELECT lifecycle_status FROM storage.file_asset WHERE file_asset_id = @asset),
                    (SELECT attempt_count FROM consent.privacy_request_task WHERE privacy_request_id = @request AND domain_code = 'NLP'),
                    EXISTS (SELECT 1 FROM analytics.product_event WHERE product_event_id = @request),
                    EXISTS (SELECT 1 FROM analytics.product_event WHERE product_event_id = @asset),
                    (SELECT count(*) FROM ops.outbox_event WHERE aggregate_id = @request AND event_type = 'PrivacyDeletionAttentionRequired.v1'),
                    (SELECT count(*) FROM chat.conversation_participant WHERE conversation_id = @request),
                    EXISTS (SELECT 1 FROM chat.conversation_participant p JOIN chat.conversation c USING (conversation_id)
                        WHERE p.conversation_id = @request AND p.member_id = @member AND p.left_at IS NOT NULL
                          AND p.muted_until IS NULL AND c.status = 'CLOSED'),
                    NOT EXISTS (SELECT 1 FROM notification.chat_push_delivery WHERE recipient_member_id = @member),
                    EXISTS (SELECT 1 FROM notification.chat_push_delivery
                            WHERE message_id = @request AND recipient_member_id = @member || '_peer')
                FROM consent.privacy_request r WHERE privacy_request_id = @request
                """);
            verify.Parameters.AddWithValue("member", memberId);
            verify.Parameters.AddWithValue("request", requestId);
            verify.Parameters.AddWithValue("asset", assetId);
            await using var result = await verify.ExecuteReaderAsync();
            Assert.True(await result.ReadAsync());
            Assert.Equal("COMPLETED", result.GetString(0));
            Assert.True(result.GetBoolean(1));
            Assert.Equal(9L, result.GetInt64(2));
            Assert.False(result.GetBoolean(3));
            Assert.Equal("DELETED", result.GetString(4));
            Assert.Equal((short)1, result.GetInt16(5)); // Completed domains were not repeated.
            Assert.False(result.GetBoolean(6));
            Assert.True(result.GetBoolean(7)); // Another member's analytics is untouched and does not block completion.
            Assert.Equal(1L, result.GetInt64(8));
            Assert.Equal(2L, result.GetInt64(9));
            Assert.True(result.GetBoolean(10));
            Assert.True(result.GetBoolean(11));
            Assert.True(result.GetBoolean(12));
        }
        finally
        {
            // Leave completed evidence intact in the disposable CI database; the database forbids reopening it.
            await using var claims = source.CreateCommand("DELETE FROM notification.chat_push_delivery WHERE device_id = @device");
            claims.Parameters.AddWithValue("device", assetId);
            await claims.ExecuteNonQueryAsync();
            await using var state = source.CreateCommand("SELECT status FROM consent.privacy_request WHERE privacy_request_id = @request");
            state.Parameters.AddWithValue("request", requestId);
            var completed = (await state.ExecuteScalarAsync() as string) == "COMPLETED";
            if (!completed)
            {
                await using var cleanup = source.CreateCommand("""
                    DELETE FROM ops.sync_change WHERE member_scope_id = @member;
                    DELETE FROM ops.outbox_event WHERE aggregate_id = @request;
                    DELETE FROM consent.privacy_deletion_asset WHERE privacy_request_id = @request;
                    DELETE FROM consent.privacy_deletion_resource WHERE privacy_request_id = @request;
                    DELETE FROM consent.privacy_request_task WHERE privacy_request_id = @request;
                    DELETE FROM consent.privacy_request WHERE privacy_request_id = @request;
                    DELETE FROM analytics.product_event WHERE product_event_id = @request;
                    DELETE FROM analytics.member_pseudonym WHERE member_id = @member;
                    DELETE FROM analytics.member_privacy_state WHERE member_id = @member;
                    DELETE FROM storage.file_asset WHERE file_asset_id = @asset;
                    DELETE FROM core.member_profile WHERE member_id = @member;
                    DELETE FROM chat.conversation_participant WHERE conversation_id = @request;
                    DELETE FROM chat.conversation WHERE conversation_id = @request;
                    DELETE FROM social.connection WHERE connection_id = @request;
                    DELETE FROM social.connection_request WHERE connection_request_id = @request;
                    DELETE FROM iam.member WHERE member_id = @member;
                    """);
                cleanup.Parameters.AddWithValue("member", memberId);
                cleanup.Parameters.AddWithValue("request", requestId);
                cleanup.Parameters.AddWithValue("asset", assetId);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }

    [PostgreSqlFact]
    public async Task Entra_failure_keeps_local_identity_and_retries_before_completing()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_TEST_POSTGRES")!);
        var member = "entra_test_" + Guid.NewGuid().ToString("N");
        var request = Guid.NewGuid().ToString("N");
        await using (var seed = source.CreateCommand("""
            INSERT INTO iam.member (member_id, community_id, status) VALUES (@member, 'olga', 'ACTIVE');
            INSERT INTO iam.member_identity (member_id, provider, provider_subject_hash, provider_subject_ciphertext)
            VALUES (@member, 'EMAIL', @request || @request, decode('00', 'hex'));
            INSERT INTO iam.member_entra_account (member_id, email_hash, tenant_id, object_id)
            VALUES (@member, @request || @request, gen_random_uuid(), gen_random_uuid());
            INSERT INTO consent.privacy_request (privacy_request_id, member_id, request_type, status)
            VALUES (@request, @member, 'DELETE', 'PROCESSING');
            """))
        {
            seed.Parameters.AddWithValue("member", member);
            seed.Parameters.AddWithValue("request", request);
            await seed.ExecuteNonQueryAsync();
        }
        var directory = new RetryingDirectory();
        var repository = new NpgsqlPrivacyDeletionRepository(source, directory);
        await repository.ProcessAsync(request, (_, _, _) => Task.CompletedTask, default);
        await using (var read = source.CreateCommand("""
            SELECT t.status, t.last_error_code,
                EXISTS (SELECT 1 FROM iam.member_identity WHERE member_id = @member),
                EXISTS (SELECT 1 FROM iam.member_entra_account WHERE member_id = @member)
            FROM consent.privacy_request_task t WHERE privacy_request_id = @request AND domain_code = 'IAM'
            """))
        {
            read.Parameters.AddWithValue("member", member);
            read.Parameters.AddWithValue("request", request);
            await using var rows = await read.ExecuteReaderAsync();
            Assert.True(await rows.ReadAsync());
            Assert.Equal("FAILED", rows.GetString(0));
            Assert.Equal("PRIVACY_ENTRA_THROTTLED", rows.GetString(1));
            Assert.True(rows.GetBoolean(2));
            Assert.True(rows.GetBoolean(3));
        }
        await using (var retry = source.CreateCommand("UPDATE consent.privacy_request_task SET next_attempt_at = CURRENT_TIMESTAMP WHERE privacy_request_id = @request AND domain_code = 'IAM'"))
        {
            retry.Parameters.AddWithValue("request", request);
            await retry.ExecuteNonQueryAsync();
        }
        directory.Succeed = true;
        await repository.ProcessAsync(request, (_, _, _) => Task.CompletedTask, default);
        await using var complete = source.CreateCommand("""
            SELECT r.status, t.evidence_code,
                EXISTS (SELECT 1 FROM iam.member_identity WHERE member_id = @member),
                EXISTS (SELECT 1 FROM iam.member_entra_account WHERE member_id = @member)
            FROM consent.privacy_request r JOIN consent.privacy_request_task t USING (privacy_request_id)
            WHERE privacy_request_id = @request AND domain_code = 'IAM'
            """);
        complete.Parameters.AddWithValue("member", member);
        complete.Parameters.AddWithValue("request", request);
        await using var result = await complete.ExecuteReaderAsync();
        Assert.True(await result.ReadAsync());
        Assert.Equal("COMPLETED", result.GetString(0));
        Assert.Equal("CORE_DELETE_V3", result.GetString(1));
        Assert.False(result.GetBoolean(2));
        Assert.False(result.GetBoolean(3));
    }

    private sealed class RetryingDirectory : IPrivacyDeletionDirectory
    {
        public bool Succeed { get; set; }
        public Task DeleteAsync(string memberId, CancellationToken ct) => Succeed ? Task.CompletedTask :
            Task.FromException(new PrivacyDeletionRetryException("PRIVACY_ENTRA_THROTTLED", TimeSpan.FromMinutes(15)));
    }

    private sealed class NoDirectoryAccount : IPrivacyDeletionDirectory
    {
        public Task DeleteAsync(string memberId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class UnexpectedModeration : IImageModerationClient
    {
        public Task<ImageModerationResult> AnalyzeAsync(byte[] normalizedJpeg, CancellationToken ct) =>
            throw new InvalidOperationException("Deleted members must never reach image processing.");
    }
}
