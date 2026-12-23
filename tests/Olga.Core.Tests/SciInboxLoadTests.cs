using Npgsql;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;
using Olga.Core.Worker;

namespace Olga.Core.Tests;

// Disposable full-setup PostgreSQL only. No external notification transport.
public sealed class SciInboxLoadTests
{
    private sealed class Sink : IOutboxEventPublisher
    {
        public Task PublishAsync(ClaimedOutboxEvent outboxEvent, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [SciDatabaseFact]
    public async Task Tied_pages_duplicate_accepts_push_replays_expiry_and_removals_under_contention()
    {
        var cs = Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!;
        await using var source = NpgsqlDataSource.Create(cs);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        var member = Guid.NewGuid().ToString("N");
        var repository = new NpgsqlSocialCapitalRepository(source, new AesIdentityProtector(Enumerable.Repeat((byte)7, 32).ToArray()));
        await using var setup = source.CreateCommand("""
            INSERT INTO iam.member(member_id,community_id,status) VALUES (@member,'olga','ACTIVE');
            INSERT INTO iam.member_identity(member_id,provider,provider_subject_hash,provider_subject_ciphertext,verified_at)
            VALUES (@member,'EMAIL',repeat(@member,2),decode('01','hex'),now());
            CREATE TEMP TABLE inviters ON COMMIT DROP AS
                SELECT @member || '_' || n::text AS id FROM generate_series(1,125) n;
            INSERT INTO iam.member(member_id,community_id,status) SELECT id,'olga','ACTIVE' FROM inviters;
            INSERT INTO social.contact_record(contact_record_id,owner_member_id,label_ciphertext,source_type,expires_at)
            SELECT id,id,decode('01','hex'),'MANUAL',now()+interval '7 days' FROM inviters;
            INSERT INTO social.contact_identifier(contact_record_pk,owner_member_id,identifier_type,identifier_hash,hash_key_version,source_type)
            SELECT r.contact_record_pk,id,'EMAIL',repeat(@member,2),'test','MANUAL'
            FROM inviters JOIN social.contact_record r ON r.contact_record_id=id;
            INSERT INTO social.contact_link(link_id,owner_member_id,contact_record_pk,origin_type,lifecycle_state)
            SELECT id,id,r.contact_record_pk,'IMPORT','INVITED' FROM inviters JOIN social.contact_record r ON r.contact_record_id=id;
            INSERT INTO social.invite_batch(batch_id,owner_member_id,status,approved_at,expires_at)
            SELECT id,id,'APPROVED',now(),now()+interval '1 day' FROM inviters;
            INSERT INTO social.invitation(invitation_id,invite_batch_pk,contact_link_pk,owner_member_id,batch_position,token_hash,expires_at)
            SELECT id,b.invite_batch_pk,l.contact_link_pk,id,1,repeat(md5(id),2),now()+interval '1 day'
            FROM inviters JOIN social.invite_batch b ON b.batch_id=id JOIN social.contact_link l ON l.link_id=id;
            """);
        setup.Parameters.AddWithValue("member", member);
        await setup.ExecuteNonQueryAsync();

        await Assert.ThrowsAsync<DomainException>(() =>
            repository.ListPendingInvitationsAsync(member, "invalid!", 50, default));
        var first = await repository.ListPendingInvitationsAsync(member, null, 50, default);
        Assert.Equal(50, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var ids = first.Items.Select(x => x.InvitationId).Take(32).ToArray();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8 };
        var publisher = new ProductNotificationOutboxEventPublisher(new Sink(), source);
        var requests = new string[ids.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length), options, async (i, ct) =>
        {
            var pair = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                repository.AcceptPendingInvitationAsync(member, ids[i], ids[i], ct)));
            Assert.Equal(pair[0], pair[1]);
            requests[i] = pair[0].ConnectionRequestId;
        });
        // Removing rows from page one must not shift the next page.
        var second = await repository.ListPendingInvitationsAsync(member, first.NextCursor, 50, default);
        Assert.NotNull(second.NextCursor);
        var last = await repository.ListPendingInvitationsAsync(member, second.NextCursor, 50, default);
        Assert.Null(last.NextCursor);
        Assert.Equal(125, first.Items.Concat(second.Items).Concat(last.Items).Select(i => i.InvitationId).Distinct().Count());

        await using var prepare = source.CreateCommand("""
            UPDATE social.connection_request SET created_at=now()-interval '2 days',expires_at=now()-interval '1 minute'
                WHERE connection_request_id=ANY(@expired);
            UPDATE social.connection_request SET status='DECLINED',responded_at=now()
                WHERE connection_request_id=ANY(@declined);
            UPDATE social.connection_request SET status='ACCEPTED',responded_at=now()
                WHERE connection_request_id=ANY(@connected);
            INSERT INTO social.connection(connection_id,member_low_id,member_high_id,accepted_request_id)
            SELECT connection_request_id,least(sender_member_id,recipient_member_id),greatest(sender_member_id,recipient_member_id),connection_request_id
            FROM social.connection_request WHERE connection_request_id=ANY(@connected);
            UPDATE social.contact_link l SET lifecycle_state='CONNECTED',consent_at=now(),connection_id=r.connection_request_id
            FROM social.connection_request r WHERE l.owner_member_id=r.recipient_member_id AND l.contact_member_id=r.sender_member_id
                AND r.connection_request_id=ANY(@connected);
            """);
        prepare.Parameters.AddWithValue("expired", requests[..8]);
        prepare.Parameters.AddWithValue("declined", requests[4..16]);
        prepare.Parameters.AddWithValue("connected", requests[24..]);
        await prepare.ExecuteNonQueryAsync();

        await Parallel.ForEachAsync(Enumerable.Range(0, 96), options, async (n, ct) =>
        {
            var i = n % ids.Length;
            var now = DateTimeOffset.UtcNow;
            await publisher.PublishAsync(new ClaimedOutboxEvent(Guid.NewGuid().ToString("N"), "CONNECTION_REQUEST",
                requests[i], "ConnectionRequestCreated.v1", "{}", now, 1, member, now.AddMinutes(1)), ct);
            if (i >= 24) await repository.RemoveConnectionAsync(ids[i], requests[i], ct);
            if (i < 8)
            {
                await using var sweep = source.CreateCommand("SELECT social.reconcile_pending_invitations(3)");
                await sweep.ExecuteScalarAsync(ct);
            }
        });
        await using var verify = source.CreateCommand("""
            SELECT social.reconcile_pending_invitations(1000);
            """);
        await verify.ExecuteNonQueryAsync();
        verify.CommandText = """
            SELECT (SELECT count(*) FROM ops.outbox_event WHERE aggregate_id=ANY(@requests)
                       AND event_type='ConnectionRequestCreated.v1')=32
                AND (SELECT count(*) FROM notification.notification WHERE resource_id=ANY(@requests)
                       AND purpose_code='CONNECTION_REQUEST' AND channel='PUSH')=8
                AND (SELECT count(DISTINCT resource_id) FROM notification.notification WHERE resource_id=ANY(@open)
                       AND purpose_code='CONNECTION_REQUEST' AND channel='PUSH' AND status='PENDING')=8
                AND (SELECT count(*) FROM social.contact_link WHERE link_id=ANY(@expired) AND lifecycle_state='JOINED')=8
                AND (SELECT count(*) FROM social.contact_link WHERE link_id=ANY(@pending) AND lifecycle_state='REQUEST_PENDING')=16
                AND (SELECT count(*) FROM social.contact_link WHERE link_id=ANY(@removed) AND lifecycle_state='REMOVED')=8
                AND (SELECT count(*) FROM social.connection WHERE connection_id=ANY(@requests) AND status='DISCONNECTED')=8
            """;
        verify.Parameters.AddWithValue("requests", requests);
        verify.Parameters.AddWithValue("open", requests[16..24]);
        verify.Parameters.AddWithValue("expired", ids[..8]);
        verify.Parameters.AddWithValue("pending", ids[8..24]);
        verify.Parameters.AddWithValue("removed", ids[24..]);
        Assert.True(await verify.ExecuteScalarAsync() is true);
    }
}
