using System.Data;
using System.Text.Json;
using Npgsql;
using Olga.Core.Application;

namespace Olga.Core.Worker;

public sealed class SciMaintenanceWorker(
    NpgsqlDataSource dataSource,
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    ILogger<SciMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), timeProvider);
        var nextMaintenance = DateTimeOffset.MinValue;
        var nextRecovery = DateTimeOffset.MinValue;
        do
        {
            await ReconcileInvitationsAsync(stoppingToken);
            try
            {
                using var scope = scopes.CreateScope();
                await ScheduledPushWorker.QueueIntentRemindersAsync(dataSource,
                    scope.ServiceProvider.GetService<IPushSender>() is not null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex,"Intent reminder pass failed"); }
            var now = timeProvider.GetUtcNow();
            if (now >= nextRecovery)
            {
                nextRecovery = now.AddMinutes(10);
                try { await RecoverPublicationsAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception) { logger.LogError(exception, "SCI_PUBLICATION_RECOVERY_FAILED"); }
                try { await RecoverInitialScoringAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception) { logger.LogError(exception, "SCI_PUBLICATION_INITIAL_RECOVERY_FAILED"); }
            }
            if (now >= nextMaintenance)
            {
                nextMaintenance = now.AddHours(1);
                await MaintainAsync(stoppingToken);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ReconcileInvitationsAsync(CancellationToken ct)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var actor = new NpgsqlCommand("SELECT ops.set_audit_context('olga_sci_maintenance')", connection, transaction);
            await actor.ExecuteNonQueryAsync(ct);
            await using var command = new NpgsqlCommand("SELECT social.reconcile_pending_invitations(@take)", connection, transaction);
            command.Parameters.AddWithValue("take", 500);
            var changed = (int)(await command.ExecuteScalarAsync(ct))!;
            await transaction.CommitAsync(ct);
            if (changed > 0) logger.LogInformation("Reconciled {Count} pending SCI links", changed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogError(exception, "SCI_INVITATION_RECONCILIATION_FAILED"); }
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await using (var actor = new NpgsqlCommand("SELECT set_config('app.actor_id','olga_sci_maintenance',true)", connection, transaction))
                await actor.ExecuteNonQueryAsync(ct);
            await using (var lease = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended('olga_sci_maintenance',0))", connection, transaction))
            {
                if (await lease.ExecuteScalarAsync(ct) is not true) { await transaction.RollbackAsync(ct); return; }
            }
            await using (var command = new NpgsqlCommand(MaintenanceSql, connection, transaction))
                await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
            logger.LogInformation("SCI relationship maintenance completed.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "SCI relationship maintenance failed; the next hourly pass will retry.");
        }
        await SnapshotAsync(ct);
    }

    // Kept apart from maintenance so a snapshot failure never rolls back the projections.
    private async Task SnapshotAsync(CancellationToken ct)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await using (var actor = new NpgsqlCommand("SELECT set_config('app.actor_id','olga_sci_maintenance',true)", connection, transaction))
                await actor.ExecuteNonQueryAsync(ct);
            await using (var command = new NpgsqlCommand(SnapshotSql, connection, transaction))
                await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
            logger.LogInformation("SCI snapshot completed.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "SCI snapshot failed; the next hourly pass will retry.");
        }
    }

    private async Task RecoverInitialScoringAsync(CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT ops.set_audit_context('olga_sci_maintenance');
            SELECT social.retry_initial_scoring(s.owner_member_id,true)
            FROM social.sci_member_state s
            JOIN social.vw_primary_intent i ON i.member_id=s.owner_member_id AND i.intent_status='READY'
            WHERE s.projection_status='RECALCULATING' AND s.projection_started_at<now()-interval '10 minutes'
              AND NOT EXISTS (SELECT 1 FROM nlp.sci_scoring_job j WHERE j.owner_member_id=s.owner_member_id
                  AND j.projection_version=s.current_projection_version AND j.status IN ('PENDING','RUNNING','FAILED','SUCCEEDED'))
            ORDER BY s.projection_started_at LIMIT @take FOR UPDATE OF s SKIP LOCKED
            """);
        command.Parameters.AddWithValue("take",50);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Replay the original completion through the same transaction if delivery
    // stalled. Never reconstruct scores or requeue a scoring job here.
    public async Task RecoverPublicationsAsync(CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            WITH latest AS (
                SELECT DISTINCT ON (j.owner_member_id) j.job_id, j.owner_member_id, j.updated_at, j.sci_scoring_job_pk
                FROM nlp.sci_scoring_job j
                JOIN social.sci_member_state s ON s.owner_member_id=j.owner_member_id
                    AND s.current_projection_version=j.projection_version AND s.primary_venture_pk=j.venture_pk
                WHERE j.status='SUCCEEDED' AND j.scored_count IS NOT NULL AND j.published_at IS NULL
                  AND (s.published_job_pk IS NULL OR j.sci_scoring_job_pk>s.published_job_pk)
                ORDER BY j.owner_member_id, j.sci_scoring_job_pk DESC
            )
            SELECT e.outbox_event_id, e.aggregate_id, e.occurred_at, e.payload_json::text, j.job_id, j.sci_scoring_job_pk
            FROM latest j JOIN ops.outbox_event e ON e.outbox_event_id='sci_done_' || md5(j.job_id)
                AND e.event_type='SciScoringCompleted.v1' AND e.aggregate_type='SCI_MEMBER'
                AND e.aggregate_id=j.owner_member_id
            WHERE j.updated_at < CURRENT_TIMESTAMP - interval '10 minutes'
              AND j.sci_scoring_job_pk>@after
            ORDER BY j.sci_scoring_job_pk LIMIT 50
            """);
        long after = 0;
        var cursor = command.Parameters.AddWithValue("after", after);
        while (!ct.IsCancellationRequested)
        {
            cursor.Value = after;
            var read = 0;
            var pending = new List<(string EventId, SciScoringCompleted Completion)>();
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    // Advance even when the event is invalid or replay fails.
                    after = reader.GetInt64(5);
                    read++;
                    using var json = JsonDocument.Parse(reader.GetString(3));
                    var envelope = new IntegrationEventEnvelope(reader.GetString(0), SciScoringCompleted.EventType,
                        "SCI_MEMBER", reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), json.RootElement);
                    if (SciScoringCompleted.TryParse(envelope, out var value) && value?.JobId == reader.GetString(4))
                        pending.Add((envelope.EventId, value!));
                }
            }
            foreach (var (eventId, completion) in pending)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<SciScoreProjectionHandler>()
                        .HandleCompletionAsync(eventId, completion, ct);
                }
                catch (Exception exception) when (!ct.IsCancellationRequested)
                {
                    logger.LogError(exception, "SCI_PUBLICATION_REPLAY_FAILED for {JobId}", completion.JobId);
                }
            }
            if (read < 50) break;
        }
    }

    // One row per member per hour at most: the day's first row is DAILY, later rows only when the counts changed.
    // The ID is per member and hour, so two workers or a rerun in the same hour insert nothing extra.
    private const string SnapshotSql = """
        WITH now_utc AS (
          SELECT date_trunc('day', CURRENT_TIMESTAMP AT TIME ZONE 'UTC') AT TIME ZONE 'UTC' AS day_start,
                 to_char(CURRENT_TIMESTAMP AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24') AS hour_key
        ), latest AS (
          SELECT summary.owner_member_id, last.snapshot_bucket_at, last.sci_count, last.potential_count,
                 last.waitlist_count, last.repository_count, last.core_count
          FROM social.sci_summary_projection summary
          CROSS JOIN LATERAL (
            SELECT snapshot.snapshot_bucket_at, snapshot.sci_count, snapshot.potential_count, snapshot.waitlist_count,
                   snapshot.repository_count, snapshot.core_count
            FROM social.sci_snapshot snapshot
            WHERE snapshot.owner_member_id=summary.owner_member_id
            ORDER BY snapshot.snapshot_bucket_at DESC, snapshot.sci_snapshot_pk DESC
            LIMIT 1) last
        )
        INSERT INTO social.sci_snapshot(snapshot_id, owner_member_id, snapshot_kind, snapshot_bucket_at, sci_count, potential_count,
          waitlist_count, repository_count, core_count, projection_version, scoring_config_id)
        SELECT 'snap_'||substr(md5(summary.owner_member_id||':'||now_utc.hour_key),1,32), summary.owner_member_id,
          CASE WHEN latest.snapshot_bucket_at IS DISTINCT FROM now_utc.day_start THEN 'DAILY' ELSE 'CONNECTION_CHANGE' END,
          now_utc.day_start, summary.sci_count, summary.potential_count, summary.waitlist_count, summary.repository_count,
          summary.core_count, summary.projection_version, summary.scoring_config_id
        FROM social.sci_summary_projection summary
        CROSS JOIN now_utc
        LEFT JOIN latest ON latest.owner_member_id=summary.owner_member_id
        WHERE summary.projection_version > 0
          AND (latest.owner_member_id IS NULL OR latest.snapshot_bucket_at IS DISTINCT FROM now_utc.day_start
            OR (latest.sci_count, latest.potential_count, latest.waitlist_count, latest.repository_count, latest.core_count)
               IS DISTINCT FROM (summary.sci_count, summary.potential_count, summary.waitlist_count, summary.repository_count, summary.core_count))
        ON CONFLICT (snapshot_id) DO NOTHING
        """;

    private const string MaintenanceSql = """
        UPDATE social.sci_product_config
        SET config_json=config_json||'{"layer_sizes":[5,15,50,150,1500],"sci_definition":"CONNECTED_NETWORK_INCLUDING_ESTIMATES_AT_LEAST_30"}'::jsonb,
            updated_at=CURRENT_TIMESTAMP
        WHERE product_config_id='SCI_PRODUCT_V1' AND status='ACTIVE'
          AND (config_json->'layer_sizes' IS NULL OR config_json->>'sci_definition' IS NULL);

        UPDATE notification.notification_policy policy
        SET status='ACTIVE',effective_from=COALESCE(effective_from,CURRENT_TIMESTAMP),effective_to=NULL,updated_at=CURRENT_TIMESTAMP
        WHERE policy.policy_version=1 AND policy.status='DRAFT'
          AND policy.purpose_code IN ('CONNECTION_REQUEST','CONNECTION_ACCEPTED','INTRODUCTION_REQUEST','SCI_HIGH_MATCH','SCI_GOAL_MILESTONE','SCI_IN_APP')
          AND NOT EXISTS (SELECT 1 FROM notification.notification_policy active
              WHERE active.status='ACTIVE' AND active.purpose_code=policy.purpose_code AND active.channel=policy.channel
                AND active.community_id IS NOT DISTINCT FROM policy.community_id);

        INSERT INTO social.sci_relationship_history(
          relationship_history_id,owner_member_id,subject_reference_id,former_contact_link_id,display_state,freeze_reason,
          last_match_score,last_band,last_layer_code,last_layer_ordinal,last_outcome_points,last_activity_at,frozen_at)
        SELECT 'history_'||substr(md5(link.owner_member_id||':'||link.contact_member_id),1,32),link.owner_member_id,
          link.contact_member_id,link.link_id,'FORMER_MEMBER','FORMER_MEMBER',contact.match_score,contact.band,
          relationship.layer_code,relationship.layer_ordinal,COALESCE(relationship.rolling_points,0),relationship.last_activity_at,CURRENT_TIMESTAMP
        FROM social.contact_link link
        JOIN iam.member member ON member.member_id=link.contact_member_id AND member.deleted_at IS NOT NULL
        LEFT JOIN social.sci_contact_projection contact ON contact.owner_member_id=link.owner_member_id AND contact.contact_link_pk=link.contact_link_pk
        LEFT JOIN social.sci_relationship_projection relationship ON relationship.owner_member_id=link.owner_member_id AND relationship.contact_link_pk=link.contact_link_pk
        WHERE link.history_freeze_reason IS DISTINCT FROM 'FORMER_MEMBER'
        ON CONFLICT(owner_member_id,subject_reference_id) DO UPDATE SET former_contact_link_id=EXCLUDED.former_contact_link_id,
          display_state='FORMER_MEMBER',freeze_reason='FORMER_MEMBER',last_match_score=EXCLUDED.last_match_score,
          last_band=EXCLUDED.last_band,last_layer_code=EXCLUDED.last_layer_code,last_layer_ordinal=EXCLUDED.last_layer_ordinal,
          last_outcome_points=EXCLUDED.last_outcome_points,last_activity_at=EXCLUDED.last_activity_at,frozen_at=EXCLUDED.frozen_at;

        UPDATE social.contact_link link SET lifecycle_state='REMOVED',history_frozen_at=CURRENT_TIMESTAMP,
          history_freeze_reason='FORMER_MEMBER',display_state='FORMER_MEMBER',last_transition_at=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP
        FROM iam.member member WHERE member.member_id=link.contact_member_id AND member.deleted_at IS NOT NULL
          AND link.history_freeze_reason IS DISTINCT FROM 'FORMER_MEMBER';

        UPDATE social.sci_contact_projection projection SET lifecycle_state='REMOVED',counts_in_sci=false,counts_in_potential=false,
          projection_state='FROZEN',frozen_at=CURRENT_TIMESTAMP,freeze_reason='FORMER_MEMBER',as_of=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP
        FROM social.contact_link link JOIN iam.member member ON member.member_id=link.contact_member_id AND member.deleted_at IS NOT NULL
        WHERE link.contact_link_pk=projection.contact_link_pk AND link.owner_member_id=projection.owner_member_id
          AND projection.freeze_reason IS DISTINCT FROM 'FORMER_MEMBER';

        UPDATE social.sci_relationship_projection projection SET projection_status='FROZEN',frozen_at=CURRENT_TIMESTAMP,
          freeze_reason='FORMER_MEMBER',updated_at=CURRENT_TIMESTAMP
        FROM social.contact_link link JOIN iam.member member ON member.member_id=link.contact_member_id AND member.deleted_at IS NOT NULL
        WHERE link.contact_link_pk=projection.contact_link_pk AND link.owner_member_id=projection.owner_member_id
          AND projection.freeze_reason IS DISTINCT FROM 'FORMER_MEMBER';

        UPDATE social.relationship_outcome
        SET status='EXPIRED',updated_at=CURRENT_TIMESTAMP
        WHERE status='PENDING' AND confirmation_due_at<=CURRENT_TIMESTAMP;

        UPDATE social.relationship_outcome
        SET status='EXPIRED',updated_at=CURRENT_TIMESTAMP
        WHERE status='VERIFIED' AND valid_until<=CURRENT_TIMESTAMP;

        WITH product AS MATERIALIZED (
          SELECT relationship_inactivity_days,
                 COALESCE((config_json#>>'{layer_sizes,0}')::int,5) AS layer_1,
                 COALESCE((config_json#>>'{layer_sizes,1}')::int,15) AS layer_2,
                 COALESCE((config_json#>>'{layer_sizes,2}')::int,50) AS layer_3,
                 COALESCE((config_json#>>'{layer_sizes,3}')::int,150) AS layer_4
          FROM social.sci_product_config WHERE status='ACTIVE' LIMIT 1
        ), links AS MATERIALIZED (
          SELECT owner_member_id,contact_link_pk,contact_member_id
          FROM social.contact_link
          WHERE lifecycle_state='CONNECTED' AND display_state='ACTIVE' AND contact_member_id IS NOT NULL
        ), statistics AS MATERIALIZED (
          SELECT link.owner_member_id,link.contact_link_pk,
                 COALESCE(sum(CASE outcome.outcome_type WHEN 'MEETING' THEN 1 WHEN 'INTRODUCTION' THEN 2 ELSE 3 END)
                   FILTER (WHERE outcome.status='VERIFIED' AND outcome.valid_until>CURRENT_TIMESTAMP),0)::numeric(8,2) AS points,
                 count(*) FILTER (WHERE outcome.status='VERIFIED' AND outcome.valid_until>CURRENT_TIMESTAMP)::int AS verified_count,
                 COALESCE(bool_or(outcome.outcome_type='INTRODUCTION' AND outcome.status='VERIFIED' AND outcome.valid_until>CURRENT_TIMESTAMP),false) AS has_introduction,
                 COALESCE(bool_or(outcome.outcome_type='RESULT' AND outcome.status='VERIFIED' AND outcome.valid_until>CURRENT_TIMESTAMP),false) AS has_result,
                 max(outcome.verified_at) FILTER (WHERE outcome.status='VERIFIED' AND outcome.valid_until>CURRENT_TIMESTAMP) AS last_activity_at
          FROM links link
          LEFT JOIN social.relationship_outcome outcome ON
            EXISTS (SELECT 1 FROM social.relationship_outcome_party p1 WHERE p1.relationship_outcome_pk=outcome.relationship_outcome_pk AND p1.member_id=link.owner_member_id)
            AND EXISTS (SELECT 1 FROM social.relationship_outcome_party p2 WHERE p2.relationship_outcome_pk=outcome.relationship_outcome_pk AND p2.member_id=link.contact_member_id)
          GROUP BY link.owner_member_id,link.contact_link_pk
        )
        INSERT INTO social.sci_relationship_projection (
          relationship_projection_id,owner_member_id,contact_link_pk,rolling_points,verified_outcome_count,
          has_introduction,has_result,tie_strength,layer_code,layer_ordinal,last_activity_at,quiet_since,calculated_at)
        SELECT 'rel_'||substr(md5(owner_member_id||':'||contact_link_pk::text),1,32),owner_member_id,contact_link_pk,
               points,verified_count,has_introduction,has_result,LEAST(100,points*10),
               CASE WHEN verified_count>0 THEN 'QUALIFIED_NETWORK' END,CASE WHEN verified_count>0 THEN 5::smallint END,
               last_activity_at,CASE WHEN last_activity_at<CURRENT_TIMESTAMP-make_interval(days => product.relationship_inactivity_days)
                 THEN last_activity_at+make_interval(days => product.relationship_inactivity_days) END,CURRENT_TIMESTAMP
        FROM statistics CROSS JOIN product
        ON CONFLICT (owner_member_id,contact_link_pk) DO UPDATE SET
          rolling_points=EXCLUDED.rolling_points,verified_outcome_count=EXCLUDED.verified_outcome_count,
          has_introduction=EXCLUDED.has_introduction,has_result=EXCLUDED.has_result,tie_strength=EXCLUDED.tie_strength,
          layer_code=EXCLUDED.layer_code,layer_ordinal=EXCLUDED.layer_ordinal,last_activity_at=EXCLUDED.last_activity_at,
          quiet_since=EXCLUDED.quiet_since,calculated_at=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP;

        WITH product AS MATERIALIZED (
          SELECT relationship_inactivity_days,
                 COALESCE((config_json#>>'{layer_sizes,0}')::int,5) AS layer_1,
                 COALESCE((config_json#>>'{layer_sizes,1}')::int,15) AS layer_2,
                 COALESCE((config_json#>>'{layer_sizes,2}')::int,50) AS layer_3,
                 COALESCE((config_json#>>'{layer_sizes,3}')::int,150) AS layer_4
          FROM social.sci_product_config WHERE status='ACTIVE' LIMIT 1
        ), ranked AS (
          SELECT projection.sci_relationship_projection_pk,projection.last_activity_at,
                 row_number() OVER(PARTITION BY projection.owner_member_id ORDER BY projection.rolling_points DESC,projection.last_activity_at DESC,projection.contact_link_pk) AS position
          FROM social.sci_relationship_projection projection
          WHERE projection.projection_status='ACTIVE' AND projection.verified_outcome_count>0
        ), final_rank AS (
          SELECT ranked.sci_relationship_projection_pk,
                 LEAST(5,(CASE WHEN position<=product.layer_1 THEN 1 WHEN position<=product.layer_2 THEN 2
                   WHEN position<=product.layer_3 THEN 3 WHEN position<=product.layer_4 THEN 4 ELSE 5 END)
                   + CASE WHEN last_activity_at<CURRENT_TIMESTAMP-make_interval(days => product.relationship_inactivity_days) THEN 1 ELSE 0 END)::smallint AS ordinal
          FROM ranked CROSS JOIN product
        )
        UPDATE social.sci_relationship_projection projection SET
          layer_ordinal=rank.ordinal,
          layer_code=CASE rank.ordinal WHEN 1 THEN 'STRATEGIC_PARTNERS' WHEN 2 THEN 'DEAL_PARTNERS'
            WHEN 3 THEN 'VERIFIED_COLLABORATORS' WHEN 4 THEN 'ACTIVE_NETWORK' ELSE 'QUALIFIED_NETWORK' END,
          updated_at=CURRENT_TIMESTAMP
        FROM final_rank rank WHERE projection.sci_relationship_projection_pk=rank.sci_relationship_projection_pk;

        SELECT social.reconcile_sci_membership();

        UPDATE social.sci_contact_projection contact SET
          layer_code=CASE WHEN contact.counts_in_sci THEN relationship.layer_code END,
          layer_ordinal=CASE WHEN contact.counts_in_sci THEN relationship.layer_ordinal END,
          outcome_points=relationship.rolling_points,tie_strength=relationship.tie_strength,
          last_activity_at=relationship.last_activity_at,as_of=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP
        FROM social.sci_relationship_projection relationship
        WHERE relationship.owner_member_id=contact.owner_member_id AND relationship.contact_link_pk=contact.contact_link_pk;

        UPDATE social.sci_reach_out_projection SET status='EXPIRED',updated_at=CURRENT_TIMESTAMP
        WHERE status='ACTIVE' AND expires_at<=CURRENT_TIMESTAMP;

        UPDATE social.sci_summary_projection summary SET
          sci_count=totals.sci_count,potential_count=totals.potential_count,waitlist_count=totals.waitlist_count,
          repository_count=totals.repository_count,total_contact_count=totals.total_contact_count,core_count=totals.core_count,
          as_of=CURRENT_TIMESTAMP,updated_at=CURRENT_TIMESTAMP
        FROM (SELECT summary_owner.owner_member_id, summary_owner.row_version AS expected_version,
          count(contact.contact_link_pk) FILTER(WHERE contact.counts_in_sci)::int sci_count,
          count(contact.contact_link_pk) FILTER(WHERE contact.band='NETWORK' AND NOT contact.counts_in_sci)::int potential_count,
          count(contact.contact_link_pk) FILTER(WHERE contact.band='WAITLIST')::int waitlist_count,
          count(contact.contact_link_pk) FILTER(WHERE contact.band='REPOSITORY')::int repository_count,
          count(contact.contact_link_pk)::int total_contact_count,
          count(contact.contact_link_pk) FILTER(WHERE contact.layer_ordinal=1)::int core_count
          FROM social.sci_summary_projection summary_owner
          LEFT JOIN social.sci_contact_projection contact ON contact.owner_member_id=summary_owner.owner_member_id AND contact.projection_state='ACTIVE'
          GROUP BY summary_owner.owner_member_id, summary_owner.row_version) totals
        WHERE summary.owner_member_id=totals.owner_member_id AND summary.row_version=totals.expected_version;
        """;
}
