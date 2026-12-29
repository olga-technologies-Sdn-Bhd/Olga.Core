using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Olga.Core.Application;
using Olga.Core.Infrastructure;
using Olga.Core.Worker;

namespace Olga.Core.Tests;

public sealed class SciPublicationTests
{
    private static readonly SciScoringCompleted Completed = new("job", "owner", 1, 201, "sci-v2", "SCI_GLOBAL_V2");

    [SciDatabaseFact]
    public async Task Late_phone_verification_keeps_one_connected_person_and_honors_discovery_choices()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(source).Options);
        var protector = new AesIdentityProtector(new byte[32]);
        var repository = new NpgsqlSocialCapitalRepository(source, protector);
        foreach (var verifiedBeforeAcceptance in new[] { true, false })
        {
            var owner = Guid.NewGuid().ToString("N");
            var peer = owner + "_peer";
            var phoneHash = owner + owner;
            await using var setup = source.CreateCommand("""
                INSERT INTO iam.member(member_id,community_id,status)
                VALUES (@owner,'olga','ACTIVE'),(@peer,'olga','ACTIVE');
                INSERT INTO core.member_profile(member_id,display_name,headline,profile_status,visibility)
                VALUES (@peer,'Member','Testing','ACTIVE','MEMBERS');
                INSERT INTO social.connection_request(connection_request_id,sender_member_id,recipient_member_id,status,expires_at)
                VALUES (@owner,@owner,@peer,'PENDING',now()+interval '1 day');
                """);
            setup.Parameters.AddWithValue("owner", owner);
            setup.Parameters.AddWithValue("peer", peer);
            await setup.ExecuteNonQueryAsync();
            await repository.ImportContactsAsync(owner, [new(owner, owner, protector.ProtectContactLabel(owner, owner, "Phone contact"),
                null, phoneHash, null, null, null, null)], 30, default);
            var lookup = new ContactIdentityHash("a", "PHONE", phoneHash);
            Assert.Empty((await repository.MatchContactsAsync(owner, [lookup], default)).IneligibleRefs);

            async Task VerifyPhone()
            {
                await using var verify = source.CreateCommand("""
                    INSERT INTO iam.member_identity(member_id,provider,provider_subject_hash,provider_subject_ciphertext,verified_at)
                    VALUES (@peer,'PHONE',@hash,decode('01','hex'),now())
                    """);
                verify.Parameters.AddWithValue("peer", peer);
                verify.Parameters.AddWithValue("hash", phoneHash);
                await verify.ExecuteNonQueryAsync();
            }

            if (verifiedBeforeAcceptance) await VerifyPhone();
            var connected = owner + "_connected";
            await ((ICoreStore)db).AcceptConnectionRequestAsync(owner, peer, owner, owner, owner, phoneHash,
                [new(connected, connected, owner, peer, protector.ProtectContactLabel(owner, connected, "Member"))], default);
            if (!verifiedBeforeAcceptance)
            {
                Assert.Equal(2, (await repository.GetSciSummaryAsync(owner, default)).TotalContactCount);
                await VerifyPhone();
            }
            var person = Assert.Single((await repository.GetSciAsync(owner, null, 10, default)).Items);
            Assert.Equal(verifiedBeforeAcceptance ? owner : connected, person.LinkId);
            var refreshed = Assert.Single((await repository.GetSciAsync(owner, null, 1, default, linkId: person.LinkId)).Items);
            Assert.Equal("CONNECTED", refreshed.LifecycleState);
            var reminder = await repository.GetSciAsync(owner, null, 1, default, linkId: owner);
            Assert.Equal(person.LinkId, Assert.Single(reminder.Items).LinkId);
            Assert.Equal(verifiedBeforeAcceptance ? null : owner, reminder.ResolvedFromLinkId);
            Assert.Empty((await repository.GetSciAsync(owner, null, 1, default, linkId: "missing")).Items);
            Assert.Empty((await repository.GetSciAsync(peer, null, 1, default, linkId: person.LinkId)).Items);
            Assert.Equal(peer, person.ContactMemberId);
            Assert.Equal("CONNECTED", person.LifecycleState);
            Assert.False(person.CanInvite);
            Assert.Equal(1, (await repository.GetSciSummaryAsync(owner, default)).TotalContactCount);
            // The old phone entry may still have its pre-acceptance score,
            // whether it became the connection or was hidden as a duplicate.
            await using (var score = source.CreateCommand("""
                    INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner,@owner,'SCI test');
                    INSERT INTO social.sci_member_state(state_id,owner_member_id,projection_status,current_projection_version)
                    VALUES (@owner,@owner,'READY',1) ON CONFLICT (owner_member_id) DO NOTHING;
                    INSERT INTO social.sci_contact_projection(projection_id,owner_member_id,contact_link_pk,
                        primary_venture_pk,lifecycle_state,match_score,band,is_estimated,projection_version)
                    SELECT @owner,@owner,l.contact_link_pk,v.venture_pk,'ESTIMATED',20,'WAITLIST',true,1
                    FROM social.contact_link l JOIN core.venture v ON v.venture_id=@owner WHERE l.link_id=@owner;
                    SELECT social.refresh_sci_totals(ARRAY[@owner]::varchar[]);
                    """))
            {
                score.Parameters.AddWithValue("owner", owner);
                await score.ExecuteNonQueryAsync();
                var current = Assert.Single((await repository.GetSciAsync(owner, null, 1, default, linkId: owner)).Items);
                Assert.Equal(person.LinkId, current.LinkId);
                Assert.Equal("CONNECTED", current.LifecycleState);
                Assert.Null(current.Score);
            }
            if (!verifiedBeforeAcceptance)
            {
                var summary = await repository.GetSciSummaryAsync(owner, default);
                Assert.Equal(1, summary.TotalContactCount);
                Assert.Equal(0, summary.WaitlistCount);
                Assert.Empty((await repository.GetSciAsync(owner, null, 10, default, "WAITLIST")).Items);
                Assert.Equal(connected, Assert.Single((await repository.GetSciAsync(owner, null, 10, default)).Items).LinkId);
            }
            Assert.Equal("CONNECTED", Assert.Single((await repository.MatchContactsAsync(owner, [lookup], default)).Matches).Relationship);
            var preferences = await repository.GetDiscoveryPreferenceAsync(peer, default);
            Assert.True(preferences.FindByPhone && preferences.FindByEmail);
            await repository.SaveDiscoveryPreferenceAsync(peer, new(false, true), preferences.ETag, default);
            var hidden = await repository.MatchContactsAsync(owner, [lookup], default);
            Assert.Empty(hidden.Matches);
            Assert.Equal("a", Assert.Single(hidden.IneligibleRefs));
            await Assert.ThrowsAsync<Olga.Core.Domain.DomainException>(() =>
                repository.CreateInviteBatchAsync(owner, new(owner, null, [owner]), owner, default));
        }
    }

    [SciDatabaseFact]
    public async Task Registration_without_work_setup_is_ready_until_first_intent_submission()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(source).Options);
        var owner = $"mem_{Guid.NewGuid():N}";
        var repository = new NpgsqlSocialCapitalRepository(source, new AesIdentityProtector(new byte[32]));
        await ((ICoreStore)db).CreateMemberAsync(new NewMemberRegistration(
            owner, "olga", "en", "SCI test", null, null, null, "HIDDEN", 0, []), default);
        await using var state = source.CreateCommand("""
            SELECT count(*) FROM social.sci_member_state WHERE owner_member_id=@owner
              AND primary_intent_set_pk IS NULL AND current_projection_version=0 AND projection_status='READY'
            """);
        state.Parameters.AddWithValue("owner", owner);
        Assert.Equal(1L, await state.ExecuteScalarAsync());
        var baseline = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal("READY", baseline.ProjectionStatus);
        Assert.Null(baseline.PublishedProjectionVersion);
        Assert.Equal("MISSING", baseline.IntentStatus);
        var polled = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal(baseline.AsOf, polled.AsOf);
        Assert.Equal(baseline.ETag, polled.ETag);
        Assert.Equal("MISSING", (await ((ICoreStore)db).ReadIntentAsync(owner, null, default)).Primary.Status);
        await using var submit = source.CreateCommand("""
            INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner,@owner,'SCI test');
            INSERT INTO nlp.venture_intent_set(intent_set_id,venture_pk,owner_member_id,intent_version,raw_text,
                structured_intent_json,valid_until,status,tag_fingerprint,previewed_at)
            SELECT @owner,venture_pk,@owner,1,'test','{}',now()+interval '1 day','PROCESSING',repeat('a',64),now()
            FROM core.venture WHERE venture_id=@owner;
            """);
        submit.Parameters.AddWithValue("owner", owner);
        await submit.ExecuteNonQueryAsync();
        var pending = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal("RECALCULATING", pending.ProjectionStatus);
        Assert.Equal("PROCESSING", pending.IntentStatus);
        Assert.NotEqual(baseline.ETag, pending.ETag);
        await using var activate = source.CreateCommand("""
            INSERT INTO nlp.nlp_intent(intent_id,member_id,context_id,intent_type,original_text,normalized_text,
                normalized_hash,status,expires_at,preprocessing_version,venture_intent_set_pk)
            SELECT @owner || kind,@owner,@owner,kind,'test','test',repeat('a',64),'MATCH_READY',
                   now()+interval '1 day','test',venture_intent_set_pk
            FROM nlp.venture_intent_set CROSS JOIN (VALUES ('OFFER'),('WANT')) AS kinds(kind)
            WHERE intent_set_id=@owner;
            SELECT nlp.activate_ready_venture_intent((@owner || 'WANT')::varchar);
            SELECT nlp.activate_ready_venture_intent((@owner || 'OFFER')::varchar);
            """);
        activate.Parameters.AddWithValue("owner", owner);
        await activate.ExecuteNonQueryAsync();
        var scoring = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal(1L, scoring.ProjectionVersion);
        Assert.Equal("RECALCULATING", scoring.ProjectionStatus);
        Assert.Equal("READY", scoring.IntentStatus);
        var eligibility = await ((ICoreStore)db).ReadIntentAsync(owner, "different_event", default);
        Assert.Equal("READY", eligibility.Primary.Status);
        Assert.False(eligibility.EventReady);
        await using var jobs = source.CreateCommand("""
            SELECT count(*) FROM nlp.sci_scoring_job
            WHERE owner_member_id=@owner AND projection_version=1 AND trigger_type='OWNER_INTENT_READY'
            """);
        jobs.Parameters.AddWithValue("owner", owner);
        Assert.Equal(1L, await jobs.ExecuteScalarAsync());
        Assert.False(await ((ICoreStore)db).RemovePrimaryIntentAsync(owner, "stale", default));
        Assert.True(await ((ICoreStore)db).RemovePrimaryIntentAsync(owner, eligibility.Primary.ETag!, default));
        var cleared = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal("MISSING", cleared.IntentStatus);
        Assert.True(cleared.ProjectionVersion > scoring.ProjectionVersion);
    }

    [SciDatabaseFact]
    public async Task Legacy_member_without_state_is_idle_with_or_without_an_unpreviewed_intent()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        var owner = $"mem_{Guid.NewGuid():N}";
        var repository = new NpgsqlSocialCapitalRepository(source, new AesIdentityProtector(new byte[32]));
        await using var setup = source.CreateCommand("""
            INSERT INTO iam.member(member_id,community_id,status) VALUES (@owner,'olga','ACTIVE');
            INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner,@owner,'Legacy');
            """);
        setup.Parameters.AddWithValue("owner", owner);
        await setup.ExecuteNonQueryAsync();
        Assert.Equal("READY", (await repository.GetSciSummaryAsync(owner, default)).ProjectionStatus);
        await using var legacy = source.CreateCommand("""
            INSERT INTO nlp.venture_intent_set(intent_set_id,venture_pk,owner_member_id,intent_version,raw_text,
                structured_intent_json,valid_until,status)
            SELECT @owner,venture_pk,@owner,1,'test','{}',now()+interval '1 day','ACTIVE'
            FROM core.venture WHERE venture_id=@owner;
            """);
        legacy.Parameters.AddWithValue("owner", owner);
        await legacy.ExecuteNonQueryAsync();
        var summary = await repository.GetSciSummaryAsync(owner, default);
        Assert.Equal("READY", summary.ProjectionStatus);
        Assert.Equal(0L, summary.ProjectionVersion);
        Assert.Null(summary.PublishedProjectionVersion);
    }

    // Provision a disposable PostgreSQL database from the full setup for this test.
    [SciDatabaseFact]
    public async Task Concurrent_completions_and_a_late_older_job_publish_only_once()
    {
        var cs = Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!;
        await using var source = NpgsqlDataSource.Create(cs);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        var owner = $"mem_{Guid.NewGuid():N}";
        await using var setup = source.CreateCommand("""
            INSERT INTO iam.member(member_id,community_id,status)
            VALUES (@owner,'olga','ACTIVE'),(@owner || '_peer','olga','ACTIVE');
            INSERT INTO core.member_profile(member_id,display_name,headline,profile_status,visibility)
            VALUES (@owner || '_peer','SCI peer','Testing','ACTIVE','MEMBERS');
            INSERT INTO social.connection_request(connection_request_id,sender_member_id,recipient_member_id,
                status,expires_at,responded_at)
            VALUES (@owner,@owner,@owner || '_peer','ACCEPTED',now()+interval '1 day',now());
            INSERT INTO social.connection(connection_id,member_low_id,member_high_id,accepted_request_id)
            VALUES (@owner,least(@owner,@owner || '_peer'),greatest(@owner,@owner || '_peer'),@owner);
            INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner,@owner,'SCI test');
            INSERT INTO nlp.venture_intent_set(intent_set_id,venture_pk,owner_member_id,intent_version,raw_text,
                structured_intent_json,valid_until,status,tag_fingerprint,previewed_at)
            SELECT @owner,venture_pk,@owner,1,'test','{}',now()+interval '1 day','ACTIVE',repeat('a',64),now()
            FROM core.venture WHERE venture_id=@owner;
            INSERT INTO social.sci_member_state(state_id,owner_member_id,primary_venture_pk,primary_intent_set_pk,
                projection_status,current_projection_version)
            SELECT @owner,@owner,venture_pk,venture_intent_set_pk,'RECALCULATING',1
            FROM nlp.venture_intent_set WHERE intent_set_id=@owner;
            INSERT INTO social.contact_record(contact_record_id,owner_member_id,label_ciphertext,source_type,expires_at)
            VALUES (@owner,@owner,decode('01','hex'),'MANUAL',now()+interval '1 day');
            INSERT INTO social.contact_link(link_id,owner_member_id,contact_record_pk,contact_member_id,
                connection_id,lifecycle_state,consent_at)
            SELECT @owner,@owner,contact_record_pk,@owner || '_peer',@owner,'CONNECTED',now()
            FROM social.contact_record WHERE contact_record_id=@owner;
            INSERT INTO nlp.sci_scoring_job(job_id,owner_member_id,venture_pk,trigger_type,dedupe_key,status,processed_count,scored_count)
            SELECT @owner || n::text,@owner,venture_pk,'OWNER_INTENT_READY',@owner || n::text,'SUCCEEDED',
                   CASE WHEN n=3 THEN 2 ELSE 1 END,CASE WHEN n=3 THEN 2 ELSE 1 END
            FROM core.venture CROSS JOIN generate_series(1,3) n WHERE venture_id=@owner ORDER BY n;
            SELECT venture_pk FROM core.venture WHERE venture_id=@owner
            """);
        setup.Parameters.AddWithValue("owner", owner);
        var venture = Assert.IsType<long>(await setup.ExecuteScalarAsync());
        // The last job deliberately lacks one history row. Even writes performed
        // before detecting the mismatch must roll back.
        await using var stage = source.CreateCommand("""
            SELECT count(*) FROM nlp.sci_scoring_job j
            JOIN social.sci_member_state s ON s.owner_member_id=j.owner_member_id
            JOIN social.contact_link l ON l.owner_member_id=j.owner_member_id
            CROSS JOIN nlp.sci_scoring_config c
            CROSS JOIN LATERAL nlp.apply_sci_link_score_v2(j.job_id,l.contact_link_pk,j.venture_pk,
                s.primary_intent_set_pk,NULL::bigint,c.scoring_config_id,
                CASE WHEN j.job_id=@owner || '2' THEN 0.55 ELSE 0.0 END,0.5,c.estimated_recency,true,
                '{}'::jsonb,'test','test',c.scorer_version,j.job_id,now(),false) result
            WHERE j.owner_member_id=@owner AND c.scoring_config_id='SCI_GLOBAL_V2' AND NOT result.promoted
            """);
        stage.Parameters.AddWithValue("owner", owner);
        Assert.Equal(3L, Assert.IsType<long>(await stage.ExecuteScalarAsync()));
        await using var before = source.CreateCommand("SELECT count(*) FROM nlp.sci_link_score WHERE owner_member_id=@owner");
        before.Parameters.AddWithValue("owner", owner);
        Assert.Equal(0L, Assert.IsType<long>(await before.ExecuteScalarAsync()));
        var options = new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(source).Options;
        async Task Deliver(int job, string delivery, int processed = 1)
        {
            await using var db = new CoreDbContext(options);
            await new SciScoreProjectionHandler(db).HandleCompletionAsync(owner + delivery,
                Completed with { JobId = owner + job, OwnerMemberId = owner, VenturePk = venture, ProcessedCount = processed },
                CancellationToken.None);
        }

        await Task.WhenAll(Deliver(2, "a"), Deliver(2, "b"));
        await Deliver(1, "late");
        await Deliver(2, "a");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Deliver(3, "incomplete", 2));
        Assert.Equal("SCI_PUBLICATION_HISTORY_MISMATCH", error.Message);
        await using var verify = source.CreateCommand("""
            SELECT s.projection_status='READY' AND j.job_id=@owner || '2' AND j.published_at IS NOT NULL
              AND (SELECT count(*) FROM nlp.sci_link_score_history WHERE owner_member_id=@owner AND promoted_to_current)=1
              AND EXISTS (SELECT 1 FROM nlp.sci_link_score_history h
                  JOIN nlp.sci_link_score c ON c.contact_link_pk=h.contact_link_pk AND c.cause_event_id=h.cause_event_id
                  JOIN social.sci_contact_projection p ON p.contact_link_pk=h.contact_link_pk
                  WHERE h.cause_event_id=j.job_id AND h.promoted_to_current AND c.match_score=h.match_score
                    AND p.match_score=h.match_score AND p.band=h.band AND p.is_estimated AND p.counts_in_sci
                    AND p.match_score=53)
              AND EXISTS (SELECT 1 FROM social.sci_summary_projection WHERE owner_member_id=@owner
                  AND sci_count=1 AND potential_count=0 AND total_contact_count=1)
              AND (SELECT count(*) FROM ops.sync_change WHERE member_scope_id=@owner AND resource_type='SCI_EVENT')=1
              AND (SELECT count(*) FROM nlp.sci_scoring_job WHERE owner_member_id=@owner AND published_at IS NOT NULL)=1
            FROM social.sci_member_state s JOIN nlp.sci_scoring_job j ON j.sci_scoring_job_pk=s.published_job_pk
            WHERE s.owner_member_id=@owner
            """);
        verify.Parameters.AddWithValue("owner", owner);
        Assert.True(await verify.ExecuteScalarAsync() is true);

        // Reproduce a pre-upgrade 53% estimate and exercise the actual migration
        // function twice. Keep all synthetic variations in a rolled-back transaction.
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var check = new NpgsqlCommand("", connection, transaction);
        check.Parameters.AddWithValue("owner", owner);
        async Task<bool> CanCommit()
        {
            await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(connection).Options);
            await db.Database.UseTransactionAsync(transaction);
            return await ((ICoreStore)db).CanReceiveCommitAsync(owner, owner + "_peer", "event", "sci", null, default);
        }
        async Task Execute(string sql)
        {
            check.CommandText = sql;
            await check.ExecuteNonQueryAsync();
        }
        async Task AssertMembership(int score, bool counted, int potential = 0)
        {
            check.CommandText = """
                SELECT p.match_score,p.counts_in_sci,s.sci_count,s.potential_count,
                       p.score_calculated_at=h.scored_at AND c.match_score=53 AND h.match_score=53
                FROM social.sci_contact_projection p
                JOIN social.sci_summary_projection s ON s.owner_member_id=p.owner_member_id
                JOIN nlp.sci_link_score c ON c.contact_link_pk=p.contact_link_pk
                JOIN nlp.sci_link_score_history h ON h.cause_event_id=c.cause_event_id AND h.contact_link_pk=c.contact_link_pk
                WHERE p.owner_member_id=@owner
                """;
            await using var row = await check.ExecuteReaderAsync();
            Assert.True(await row.ReadAsync());
            Assert.Equal(score, (int)row.GetInt16(0));
            Assert.Equal(counted, row.GetBoolean(1));
            Assert.Equal(counted ? 1 : 0, row.GetInt32(2));
            Assert.Equal(potential, row.GetInt32(3));
            Assert.True(row.GetBoolean(4));
        }
        const string repair = "SELECT social.reconcile_sci_estimates()";
        await Execute("""
            UPDATE social.sci_contact_projection SET counts_in_sci=false WHERE owner_member_id=@owner;
            UPDATE social.sci_summary_projection SET sci_count=0,potential_count=1 WHERE owner_member_id=@owner;
            """);
        Assert.False(await CanCommit());
        await Execute(repair);
        await AssertMembership(53, true);
        check.CommandText = "SELECT row_version FROM social.sci_contact_projection WHERE owner_member_id=@owner";
        Assert.True(await CanCommit());
        var version = await check.ExecuteScalarAsync();
        await Execute(repair);
        check.CommandText = "SELECT row_version FROM social.sci_contact_projection WHERE owner_member_id=@owner";
        Assert.Equal(version, await check.ExecuteScalarAsync());
        await Execute("UPDATE social.sci_summary_projection SET sci_count=0,potential_count=1 WHERE owner_member_id=@owner");
        await Execute(repair);
        await AssertMembership(53, true);
        await transaction.SaveAsync("before_context_change");
        await Execute("""
            INSERT INTO core.venture(venture_id,owner_member_id,name) VALUES (@owner || '_old',@owner,'Previous business');
            UPDATE social.sci_contact_projection SET primary_venture_pk=(
                SELECT venture_pk FROM core.venture WHERE venture_id=@owner || '_old'
            ) WHERE owner_member_id=@owner;
            """);
        await Execute(repair);
        await AssertMembership(53, false);
        check.CommandText = "SELECT freeze_reason='CONTEXT_CHANGED' FROM social.sci_contact_projection WHERE owner_member_id=@owner";
        Assert.True(await check.ExecuteScalarAsync() is true);
        await transaction.RollbackAsync("before_context_change");
        await transaction.SaveAsync("before_hidden");
        await Execute("UPDATE core.member_profile SET visibility='HIDDEN' WHERE member_id=@owner || '_peer'");
        await AssertMembership(53, false);
        await transaction.RollbackAsync("before_hidden");
        await transaction.SaveAsync("before_block");
        await Execute("""
            UPDATE social.sci_contact_projection SET layer_code='STRATEGIC_PARTNERS',layer_ordinal=1,outcome_points=1
            WHERE owner_member_id=@owner
            """);
        await Execute("INSERT INTO social.member_block(blocker_member_id,blocked_member_id) VALUES (@owner || '_peer',@owner)");
        await Execute(repair);
        await AssertMembership(53, false);
        check.CommandText = "SELECT layer_code IS NULL AND layer_ordinal IS NULL FROM social.sci_contact_projection WHERE owner_member_id=@owner";
        Assert.True(await check.ExecuteScalarAsync() is true);
        Assert.False(await CanCommit());
        await transaction.RollbackAsync("before_block");
        await transaction.SaveAsync("before_confirmation");
        await Execute("UPDATE social.sci_contact_projection SET is_estimated=false,counts_in_sci=false WHERE owner_member_id=@owner");
        await Execute(repair);
        await AssertMembership(53, true);
        await transaction.RollbackAsync("before_confirmation");
        await Execute("UPDATE social.sci_contact_projection SET counts_in_sci=false,match_score=30 WHERE owner_member_id=@owner");
        await Execute(repair);
        await AssertMembership(30, true);
        await Execute("UPDATE social.connection SET status='DISCONNECTED',disconnected_at=now() WHERE connection_id=@owner");
        await Execute(repair);
        await AssertMembership(30, false, potential: 1);
        await Execute("""
            UPDATE social.connection SET status='ACTIVE',disconnected_at=NULL WHERE connection_id=@owner;
            UPDATE social.sci_contact_projection SET match_score=29,band='WAITLIST' WHERE owner_member_id=@owner;
            UPDATE social.sci_summary_projection SET potential_count=0,waitlist_count=1 WHERE owner_member_id=@owner;
            """);
        await Execute(repair);
        await AssertMembership(29, false);
        await transaction.RollbackAsync();

        // An actual cascade removes the staged history. Only the recorded missing
        // link may be discounted, unlike the incomplete job above.
        await using var remove = source.CreateCommand("""
            UPDATE nlp.sci_scoring_job SET processed_count=1,scored_count=1,
                scored_links=ARRAY(SELECT contact_link_pk FROM social.contact_link WHERE owner_member_id=@owner)
            WHERE job_id=@owner || '3';
            DELETE FROM social.contact_record WHERE owner_member_id=@owner;
            SELECT sci_count=0 AND total_contact_count=0 FROM social.sci_summary_projection WHERE owner_member_id=@owner
            """);
        remove.Parameters.AddWithValue("owner", owner);
        Assert.True(await remove.ExecuteScalarAsync() is true);
        // Lose the original delivery, then race recovery passes against the same
        // persisted completion. The scoring inputs have already been removed.
        await using var stale = source.CreateCommand("""
            UPDATE nlp.sci_scoring_job SET updated_at=now()-interval '15 minutes' WHERE job_id=@job;
            INSERT INTO ops.outbox_event(outbox_event_id,aggregate_type,aggregate_id,event_type,payload_json)
            VALUES ('sci_done_' || md5(@job),'SCI_MEMBER',@owner,'SciScoringCompleted.v1',@payload::jsonb)
            """);
        stale.Parameters.AddWithValue("job", owner + "3");
        stale.Parameters.AddWithValue("owner", owner);
        stale.Parameters.AddWithValue("payload", JsonSerializer.Serialize(Completed with
        {
            JobId = owner + "3", OwnerMemberId = owner, VenturePk = venture, ProcessedCount = 1
        }));
        await stale.ExecuteNonQueryAsync();
        await using var services = new ServiceCollection()
            .AddScoped(_ => new CoreDbContext(options))
            .AddScoped<SciScoreProjectionHandler>().BuildServiceProvider();
        using var worker = new SciMaintenanceWorker(source, services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, NullLogger<SciMaintenanceWorker>.Instance);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => worker.RecoverPublicationsAsync(CancellationToken.None)));
        await using var recovered = source.CreateCommand("""
            SELECT count(*) FROM ops.sync_change WHERE resource_type='SCI_EVENT'
                AND resource_id='sci_done_' || md5(@job)
            """);
        recovered.Parameters.AddWithValue("job", owner + "3");
        Assert.Equal(1L, Assert.IsType<long>(await recovered.ExecuteScalarAsync()));

        await using var published = source.CreateCommand("""
            SELECT published_at IS NOT NULL AND cardinality(scored_links)=0
            FROM nlp.sci_scoring_job WHERE job_id=@owner || '3'
            """);
        published.Parameters.AddWithValue("owner", owner);
        Assert.True(await published.ExecuteScalarAsync() is true);
        await Deliver(3, "after_delete");
    }

    [Theory]
    [InlineData(201, 201, 0, 0, 0, true)]
    [InlineData(201, 200, 1, 0, 1, true)]
    [InlineData(201, 0, 201, 0, 201, true)]
    [InlineData(201, null, 0, 0, 0, true)]
    [InlineData(200, 200, 0, 0, 0, false)]
    [InlineData(201, 200, 0, 0, 0, false)]
    [InlineData(201, 200, 1, 1, 1, false)]
    [InlineData(201, 200, 1, 0, 0, false)]
    public void Publication_requires_complete_accounting(int visited, int? scored, int skipped,
        int failed, int skippedLinks, bool expected) =>
        Assert.Equal(expected, Completed.MatchesJobCounts(visited, scored, skipped, failed, skippedLinks));

    [Fact]
    public void Zero_contacts_is_a_valid_completion() =>
        Assert.True((Completed with { ProcessedCount = 0 }).MatchesJobCounts(0, 0, 0, 0, 0));

    [Fact]
    public void Completion_requires_a_matching_owner_and_scorer()
    {
        var envelope = new IntegrationEventEnvelope("evt", SciScoringCompleted.EventType, "SCI_MEMBER",
            "owner", DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(Completed));
        Assert.True(SciScoringCompleted.TryParse(envelope, out var parsed));
        Assert.Equal(Completed, parsed);
        Assert.False(SciScoringCompleted.TryParse(envelope with { AggregateId = "other" }, out _));
        Assert.False(SciScoringCompleted.TryParse(envelope with
        {
            Data = JsonSerializer.SerializeToElement(Completed with { ScorerVersion = "" })
        }, out _));
        Assert.False(SciScoringCompleted.TryParse(envelope with { Data = JsonSerializer.SerializeToElement(new { }) }, out _));
    }
}

public sealed class SciDatabaseFactAttribute : FactAttribute
{
    public SciDatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")))
            Skip = "Provide a disposable full-setup PostgreSQL database ending in _test.";
    }
}
