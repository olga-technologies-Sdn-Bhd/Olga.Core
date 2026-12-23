using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Infrastructure;

namespace Olga.Core.Worker;

// Exact contract emitted by nlp.apply_sci_link_score_v2.
public sealed record SciLinkScoreChanged(
    [property: JsonPropertyName("link_id")] string LinkId,
    [property: JsonPropertyName("owner_member_id")] string OwnerMemberId,
    [property: JsonPropertyName("venture_pk")] long VenturePk,
    [property: JsonPropertyName("score")] short Score,
    [property: JsonPropertyName("band")] string Band,
    [property: JsonPropertyName("is_estimated")] bool IsEstimated,
    [property: JsonPropertyName("semantic_component")] decimal SemanticComponent,
    [property: JsonPropertyName("complementarity_component")] decimal ComplementarityComponent,
    [property: JsonPropertyName("recency_component")] decimal RecencyComponent,
    [property: JsonPropertyName("scorer_version")] string ScorerVersion,
    [property: JsonPropertyName("scoring_config_id")] string ScoringConfigId,
    [property: JsonPropertyName("cause_event_id")] string CauseEventId)
{
    public const string EventType = "SciLinkScoreChanged.v2";

    public static bool TryParse(IntegrationEventEnvelope envelope, out SciLinkScoreChanged? value)
    {
        value = null;
        if (!string.Equals(envelope.EventType, EventType, StringComparison.Ordinal)
            || !string.Equals(envelope.AggregateType, "SCI_LINK", StringComparison.Ordinal)) return false;
        try
        {
            value = envelope.Data.Deserialize<SciLinkScoreChanged>();
            return value is not null
                && value.LinkId is { Length: > 0 and <= 64 } && value.OwnerMemberId is { Length: > 0 and <= 64 }
                && value.VenturePk > 0 && value.Score is >= 0 and <= 100
                && value.Band is "REPOSITORY" or "WAITLIST" or "NETWORK"
                && value.SemanticComponent is >= 0 and <= 1
                && value.ComplementarityComponent is >= 0 and <= 1
                && value.RecencyComponent is >= 0 and <= 1
                && value.ScoringConfigId is { Length: > 0 and <= 64 }
                && value.CauseEventId is { Length: > 0 and <= 64 }
                && string.Equals(envelope.AggregateId, value.LinkId, StringComparison.Ordinal);
        }
        catch (JsonException) { return false; }
    }
}

public sealed record SciScoringCompleted(
    [property: JsonPropertyName("job_id")] string JobId,
    [property: JsonPropertyName("owner_member_id")] string OwnerMemberId,
    [property: JsonPropertyName("venture_pk")] long VenturePk,
    [property: JsonPropertyName("processed_count")] int ProcessedCount,
    [property: JsonPropertyName("scorer_version")] string ScorerVersion,
    [property: JsonPropertyName("scoring_config_id")] string ScoringConfigId)
{
    public const string EventType="SciScoringCompleted.v1";

    public bool MatchesJobCounts(int visited, int? scored, int skipped, int failed, int skippedLinks) =>
        visited == ProcessedCount && failed == 0 && skipped >= 0 && skipped <= visited
        && (scored is null || (scored == visited - skipped && skipped == skippedLinks));

    public static bool TryParse(IntegrationEventEnvelope envelope,out SciScoringCompleted? value)
    {
        value=null;
        if(envelope.EventType!=EventType||envelope.AggregateType!="SCI_MEMBER") return false;
        try
        {
            value=envelope.Data.Deserialize<SciScoringCompleted>();
            return value is { JobId.Length: > 0 and <= 64, OwnerMemberId.Length: > 0 and <= 64,
                VenturePk: > 0, ProcessedCount: >= 0, ScoringConfigId.Length: > 0 and <= 64,
                ScorerVersion.Length: > 0 and <= 128 } && envelope.AggregateId == value.OwnerMemberId;
        }
        catch(JsonException){return false;}
    }
}

public sealed class SciScoreProjectionHandler(CoreDbContext db)
{
    public async Task HandleCompletionAsync(string eventId,SciScoringCompleted completed,CancellationToken ct)
    {
        var connection=(NpgsqlConnection)db.Database.GetDbConnection();var close=connection.State!=ConnectionState.Open;
        if(close) await connection.OpenAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        try
        {
            await using(var advisory=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@event_id,0))",connection,transaction))
            {Add(advisory,"event_id",eventId);await advisory.ExecuteNonQueryAsync(ct);}
            await using(var seen=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM ops.sync_change WHERE resource_type='SCI_EVENT' AND resource_id=@event_id)",connection,transaction))
            {Add(seen,"event_id",eventId);if((bool)(await seen.ExecuteScalarAsync(ct)??false)){await transaction.CommitAsync(ct);return;}}
            if (!await PublishAsync(connection, transaction, completed, ct)) return;
            await ProjectSummaryAsync(connection,transaction,completed.OwnerMemberId,completed.ScorerVersion,completed.ScoringConfigId,ct);
            await ProjectReachOutAsync(connection,transaction,completed.OwnerMemberId,ct);
            await EnsureGoalAndMilestonesAsync(connection,transaction,completed.OwnerMemberId,ct);
            await using(var sync=new NpgsqlCommand("""
                INSERT INTO ops.sync_change(community_id,member_scope_id,resource_type,resource_id,change_type,payload_json,expires_at)
                SELECT member.community_id,@owner_member_id,'SCI_EVENT',@event_id,'UPSERT',@payload,CURRENT_TIMESTAMP+interval '30 days'
                FROM iam.member member WHERE member.member_id=@owner_member_id
                """,connection,transaction))
            {Add(sync,"owner_member_id",completed.OwnerMemberId);Add(sync,"event_id",eventId);sync.Parameters.Add("payload",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(completed);await sync.ExecuteNonQueryAsync(ct);}
            await transaction.CommitAsync(ct);
        }
        finally{if(close) await connection.CloseAsync();}
    }

    public async Task HandleAsync(string eventId, SciLinkScoreChanged change, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var close = connection.State != ConnectionState.Open;
        if (close) await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            await using (var advisory = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@event_id,0))", connection, transaction))
            { Add(advisory, "event_id", eventId); await advisory.ExecuteNonQueryAsync(ct); }

            await using (var seen = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM ops.sync_change WHERE resource_type='SCI_EVENT' AND resource_id=@event_id)", connection, transaction))
            {
                Add(seen, "event_id", eventId);
                if ((bool)(await seen.ExecuteScalarAsync(ct) ?? false)) { await transaction.CommitAsync(ct); return; }
            }

            // Hold the projection row lock through summary and contact writes. A new intent
            // can advance the version only after this event commits or is discarded.
            await using (var current = new NpgsqlCommand("""
                SELECT 1
                FROM social.sci_member_state state
                JOIN nlp.sci_scoring_job job ON job.owner_member_id=state.owner_member_id
                  AND job.venture_pk=state.primary_venture_pk AND job.projection_version=state.current_projection_version
                WHERE job.job_id=@job_id AND state.owner_member_id=@owner_member_id AND state.primary_venture_pk=@venture_pk
                  AND job.scored_count IS NULL
                  AND (state.published_job_pk IS NULL OR state.published_job_pk < job.sci_scoring_job_pk)
                FOR UPDATE OF state
                """, connection, transaction))
            {
                Add(current, "job_id", change.CauseEventId);
                Add(current, "owner_member_id", change.OwnerMemberId);
                current.Parameters.AddWithValue("venture_pk", change.VenturePk);
                if (await current.ExecuteScalarAsync(ct) is null) return;
            }

            await ProjectContactAsync(connection, transaction, eventId, change, ct);
            await ProjectSummaryAsync(connection, transaction, change.OwnerMemberId,change.ScorerVersion,change.ScoringConfigId, ct);
            await ProjectReachOutAsync(connection, transaction, change.OwnerMemberId, ct);
            await EnsureGoalAndMilestonesAsync(connection, transaction, change.OwnerMemberId, ct);

            await using (var sync = new NpgsqlCommand("""
                INSERT INTO ops.sync_change (community_id, member_scope_id, resource_type, resource_id, change_type, payload_json, expires_at)
                SELECT m.community_id, @owner_member_id, 'SCI_EVENT', @event_id, 'UPSERT', @payload, CURRENT_TIMESTAMP + interval '30 days'
                FROM iam.member m WHERE m.member_id=@owner_member_id
                """, connection, transaction))
            {
                Add(sync, "owner_member_id", change.OwnerMemberId); Add(sync, "event_id", eventId);
                sync.Parameters.Add("payload", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(change);
                await sync.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        finally { if (close) await connection.CloseAsync(); }
    }

    // The database contains the entire scored page history before the completion
    // event is emitted. One owner lock serializes publication with intent changes.
    private static async Task<bool> PublishAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SciScoringCompleted completed, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT j.scored_count, j.processed_count, j.skipped_count, j.failed_count,
                   j.sci_scoring_job_pk, cardinality(j.skipped_links)
            FROM social.sci_member_state s
            JOIN nlp.sci_scoring_job j ON j.owner_member_id=s.owner_member_id
              AND j.venture_pk=s.primary_venture_pk AND j.projection_version=s.current_projection_version
            WHERE j.job_id=@job_id AND j.status='SUCCEEDED' AND j.published_at IS NULL
              AND s.owner_member_id=@owner AND s.primary_venture_pk=@venture
              AND (s.published_job_pk IS NULL OR s.published_job_pk < j.sci_scoring_job_pk)
              AND (j.scored_count IS NOT NULL OR (s.projection_status='RECALCULATING'
                   AND j.trigger_type IN ('OWNER_INTENT_READY','ADMIN_FULL_RESCORE','PROJECTION_VERSION_REPAIR')))
            FOR UPDATE OF s, j
            """, connection, transaction);
        Add(command, "job_id", completed.JobId);
        Add(command, "owner", completed.OwnerMemberId);
        command.Parameters.AddWithValue("venture", completed.VenturePk);
        int? scored;
        long jobPk;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return false;
            scored = reader.IsDBNull(0) ? null : reader.GetInt32(0);
            if (!completed.MatchesJobCounts(reader.GetInt32(1), scored, reader.GetInt32(2),
                    reader.GetInt32(3), reader.GetInt32(5)))
                throw new InvalidOperationException("SCI_PUBLICATION_COUNT_MISMATCH");
            jobPk = reader.GetInt64(4);
        }

        if (scored.HasValue)
        {
            // Lock links before taking the publication snapshot. A concurrent removal
            // either commits first or freezes the newly published contact afterwards.
            command.CommandText = """
                SELECT contact_link_pk FROM social.contact_link
                WHERE owner_member_id=@owner ORDER BY contact_link_pk FOR UPDATE
                """;
            await command.ExecuteNonQueryAsync(ct);
            // A hard deletion cascades to staged history. Discount only exact
            // link IDs recorded at scoring time that no longer exist.
            command.CommandText = """
                SELECT count(*)::int
                FROM nlp.sci_scoring_job j CROSS JOIN LATERAL unnest(j.scored_links) ids(pk)
                WHERE j.job_id=@job_id AND cardinality(j.scored_links)=j.scored_count
                  AND NOT EXISTS (SELECT 1 FROM social.contact_link l WHERE l.contact_link_pk=ids.pk)
                """;
            var deleted = (int)(await command.ExecuteScalarAsync(ct))!;
            await ProjectContactsAsync(connection, transaction, completed, scored.Value - deleted, ct);
            command.CommandText = """
                UPDATE nlp.sci_scoring_job SET published_at=clock_timestamp(), skipped_links='{}', scored_links='{}' WHERE job_id=@job_id
                """;
            await command.ExecuteNonQueryAsync(ct);
        }

        command.CommandText = """
            UPDATE social.sci_member_state SET projection_status='READY',
                projection_completed_at=CURRENT_TIMESTAMP, projection_error_code=NULL,
                published_job_pk=COALESCE(@published, published_job_pk), updated_at=CURRENT_TIMESTAMP
            WHERE owner_member_id=@owner
            """;
        command.Parameters.Add("published", NpgsqlDbType.Bigint).Value = scored.HasValue ? jobPk : DBNull.Value;
        await command.ExecuteNonQueryAsync(ct);
        return true;
    }

    private static async Task ProjectContactsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        SciScoringCompleted completed, int expected, CancellationToken ct)
    {
        const string batch = """
            SELECT h.sci_link_score_history_pk, h.contact_link_pk, h.match_score, h.band, h.is_estimated, h.scored_at,
                   'sciv2_' || substr(md5(h.score_run_id),1,32) AS event_id
            FROM nlp.sci_link_score_history h
            JOIN nlp.sci_scoring_config config ON config.sci_scoring_config_pk=h.sci_scoring_config_pk
            JOIN state ON state.primary_intent_set_pk=h.owner_intent_set_pk
            WHERE h.cause_event_id=@cause_event_id AND h.owner_member_id=@owner_member_id
              AND h.venture_pk=@venture_pk AND NOT h.promoted_to_current
              AND h.scorer_version=@scorer_version AND config.scoring_config_id=@scoring_config_id
            """;
        // Copy the exact stored result. Recomputing from rounded components can
        // change a score at a band boundary. Only eligible upserts may promote.
        const string promotion = """
            promoted AS (
                UPDATE nlp.sci_link_score_history h SET promoted_to_current=true
                FROM incoming i JOIN upserted u ON u.contact_link_pk=i.contact_link_pk
                WHERE h.sci_link_score_history_pk=i.sci_link_score_history_pk AND NOT h.promoted_to_current
                RETURNING h.*
            ), current_scores AS (
                INSERT INTO nlp.sci_link_score (
                    score_id, contact_link_pk, venture_pk, owner_member_id, contact_venture_pk,
                    owner_intent_set_pk, contact_intent_set_pk, sci_scoring_config_pk, raw_fit,
                    calibrated_score, relationship_role, competitor_overlay, qualification_met,
                    placement_state, below_exit_count, is_stale, model_version, preprocessing_version,
                    scorer_version, scored_at, match_score, band, semantic_component,
                    complementarity_component, recency_component, is_estimated, explanation_json, cause_event_id)
                SELECT 'score_' || md5(score_run_id), contact_link_pk, venture_pk, owner_member_id, NULL,
                       owner_intent_set_pk, contact_intent_set_pk, sci_scoring_config_pk, raw_fit,
                       match_score, CASE WHEN is_estimated THEN 'ESTIMATED' ELSE 'COMPLEMENTARY' END,
                       false, true, CASE WHEN band='NETWORK' THEN 'IN_SCI' ELSE 'BELOW_GATE' END,
                       0, false, model_version, preprocessing_version, scorer_version, scored_at,
                       match_score, band, semantic_component, complementarity_component, recency_component,
                       is_estimated, explanation_json, cause_event_id
                FROM promoted
                ON CONFLICT (contact_link_pk, venture_pk) DO UPDATE SET
                    owner_intent_set_pk=EXCLUDED.owner_intent_set_pk, contact_intent_set_pk=EXCLUDED.contact_intent_set_pk,
                    sci_scoring_config_pk=EXCLUDED.sci_scoring_config_pk, raw_fit=EXCLUDED.raw_fit,
                    calibrated_score=EXCLUDED.calibrated_score, relationship_role=EXCLUDED.relationship_role,
                    placement_state=EXCLUDED.placement_state, below_exit_count=0, is_stale=false,
                    model_version=EXCLUDED.model_version, preprocessing_version=EXCLUDED.preprocessing_version,
                    scorer_version=EXCLUDED.scorer_version, scored_at=EXCLUDED.scored_at,
                    match_score=EXCLUDED.match_score, band=EXCLUDED.band, semantic_component=EXCLUDED.semantic_component,
                    complementarity_component=EXCLUDED.complementarity_component, recency_component=EXCLUDED.recency_component,
                    is_estimated=EXCLUDED.is_estimated, explanation_json=EXCLUDED.explanation_json,
                    cause_event_id=EXCLUDED.cause_event_id, updated_at=CURRENT_TIMESTAMP
            ), link_events AS (
                INSERT INTO ops.outbox_event(outbox_event_id,aggregate_type,aggregate_id,event_type,payload_json,occurred_at)
                SELECT 'sciv2_' || md5(h.score_run_id),'SCI_LINK',l.link_id,'SciLinkScoreChanged.v2',
                       jsonb_build_object('link_id',l.link_id,'owner_member_id',h.owner_member_id,
                          'venture_pk',h.venture_pk,'score',h.match_score,'band',h.band,'is_estimated',h.is_estimated,
                          'semantic_component',h.semantic_component,'complementarity_component',h.complementarity_component,
                          'recency_component',h.recency_component,'scorer_version',h.scorer_version,
                          'scoring_config_id',@scoring_config_id,'cause_event_id',h.cause_event_id),h.scored_at
                FROM promoted h JOIN social.contact_link l ON l.contact_link_pk=h.contact_link_pk
                ON CONFLICT (outbox_event_id) DO NOTHING
            ),
            """;
        await using var command = new NpgsqlCommand(ContactProjectionSql(batch, promotion), connection, transaction);
        Add(command, "cause_event_id", completed.JobId);
        Add(command, "owner_member_id", completed.OwnerMemberId);
        Add(command, "scorer_version", completed.ScorerVersion);
        Add(command, "scoring_config_id", completed.ScoringConfigId);
        command.Parameters.AddWithValue("venture_pk", completed.VenturePk);
        if (await command.ExecuteScalarAsync(ct) is not long applied || applied != expected)
            throw new InvalidOperationException("SCI_PUBLICATION_HISTORY_MISMATCH");

        // Links can expire between scoring and publication, or be absent from
        // the eligible page entirely. Preserve their scores outside active totals.
        command.CommandText = """
            UPDATE social.sci_contact_projection p
            SET projection_state='FROZEN', frozen_at=clock_timestamp(), freeze_reason='REMOVED',
                counts_in_sci=false, counts_in_potential=false, as_of=clock_timestamp(), updated_at=clock_timestamp()
            FROM social.contact_link l JOIN social.contact_record r ON r.contact_record_pk=l.contact_record_pk
            WHERE p.owner_member_id=@owner_member_id AND l.owner_member_id=p.owner_member_id
              AND p.contact_link_pk=l.contact_link_pk AND p.projection_state='ACTIVE'
              AND (l.lifecycle_state='REMOVED' OR r.status<>'ACTIVE'
                   OR (l.lifecycle_state<>'CONNECTED' AND r.expires_at<=CURRENT_TIMESTAMP))
            """;
        await command.ExecuteNonQueryAsync(ct);

        // A skipped score only belongs to the venture that produced it.
        // Freeze obsolete context without changing the stored score or its date.
        command.CommandText = """
            UPDATE social.sci_contact_projection p
            SET projection_state='FROZEN', frozen_at=clock_timestamp(), freeze_reason='CONTEXT_CHANGED',
                counts_in_sci=false, counts_in_potential=false, as_of=clock_timestamp(), updated_at=clock_timestamp()
            WHERE p.owner_member_id=@owner_member_id AND p.projection_state='ACTIVE'
              AND p.primary_venture_pk IS DISTINCT FROM @venture_pk;

            UPDATE social.sci_contact_projection p
            SET projection_version=s.current_projection_version, reason_code='RETAINED_PENDING_INPUT',
                as_of=clock_timestamp(), updated_at=clock_timestamp()
            FROM social.sci_member_state s JOIN nlp.sci_scoring_job j ON j.owner_member_id=s.owner_member_id
            WHERE p.owner_member_id=@owner_member_id AND s.owner_member_id=p.owner_member_id
              AND j.job_id=@cause_event_id AND p.primary_venture_pk=s.primary_venture_pk
              AND (p.contact_link_pk=ANY(j.skipped_links) OR (NOT p.is_estimated AND EXISTS (
                  SELECT 1 FROM nlp.sci_link_score_history h
                  WHERE h.cause_event_id=j.job_id AND h.contact_link_pk=p.contact_link_pk AND h.is_estimated
                    AND NOT h.promoted_to_current)))
              AND p.projection_state='ACTIVE' AND p.projection_version <= s.current_projection_version;

            SELECT social.reconcile_sci_membership(@owner_member_id);
            """;
        await command.ExecuteNonQueryAsync(ct);

        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM social.sci_contact_projection p
                JOIN social.sci_member_state s ON s.owner_member_id=p.owner_member_id
                WHERE p.owner_member_id=@owner_member_id AND p.projection_state='ACTIVE'
                  AND p.projection_version <> s.current_projection_version)
            """;
        if (await command.ExecuteScalarAsync(ct) is true)
            throw new InvalidOperationException("SCI_PUBLICATION_INCOMPLETE");
    }

    // Rolling upgrades can still deliver events for jobs started by the legacy worker.
    private static async Task ProjectContactAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string eventId, SciLinkScoreChanged change, CancellationToken ct)
    {
        const string single = """
            SELECT contact_link_pk, @score AS match_score, @band AS band, @is_estimated AS is_estimated,
                   CURRENT_TIMESTAMP AS scored_at, @event_id AS event_id
            FROM social.contact_link WHERE owner_member_id=@owner_member_id AND link_id=@link_id
            """;
        await using var command = new NpgsqlCommand(ContactProjectionSql(single), connection, transaction);
        Bind(command, eventId, change);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string ContactProjectionSql(string incoming, string promotion = "") => $"""
            WITH state AS (
                SELECT current_projection_version, primary_intent_set_pk FROM social.sci_member_state
                WHERE owner_member_id=@owner_member_id AND primary_venture_pk=@venture_pk
            ), incoming AS (
                {incoming}
            ), source AS (
                SELECT l.contact_link_pk, l.link_id,
                       CASE WHEN cr.status<>'ACTIVE' OR (l.lifecycle_state<>'CONNECTED' AND cr.expires_at<=CURRENT_TIMESTAMP)
                            THEN 'REMOVED' ELSE l.lifecycle_state END AS lifecycle_state,
                       i.match_score, i.band, i.is_estimated, i.scored_at, i.event_id,
                       (NOT i.is_estimated OR l.contact_member_id IS NULL OR EXISTS (
                           SELECT 1 FROM social.sci_visible_profile_link v WHERE v.contact_link_pk=l.contact_link_pk
                       )) AS input_visible,
                       COALESCE(r.rolling_points,0) AS rolling_points, COALESCE(r.tie_strength,0) AS tie_strength,
                       r.layer_code, r.layer_ordinal, r.last_activity_at,
                       EXISTS (
                           SELECT 1 FROM social.member_block b
                           WHERE b.removed_at IS NULL AND l.contact_member_id IS NOT NULL
                             AND ((b.blocker_member_id=l.owner_member_id AND b.blocked_member_id=l.contact_member_id)
                               OR (b.blocker_member_id=l.contact_member_id AND b.blocked_member_id=l.owner_member_id))
                       ) AS is_blocked, state.current_projection_version,
                       (active.contact_link_pk IS NOT NULL AND i.band='NETWORK'
                           AND (NOT i.is_estimated OR i.match_score>=30)) AS contributes
                FROM incoming i JOIN social.contact_link l ON l.contact_link_pk=i.contact_link_pk
                JOIN social.contact_record cr ON cr.contact_record_pk=l.contact_record_pk CROSS JOIN state
                LEFT JOIN social.sci_active_connection active
                  ON active.contact_link_pk=l.contact_link_pk AND active.owner_member_id=l.owner_member_id
                LEFT JOIN social.sci_relationship_projection r
                  ON r.owner_member_id=l.owner_member_id AND r.contact_link_pk=l.contact_link_pk
                WHERE l.owner_member_id=@owner_member_id
            ), previous AS (
                SELECT p.contact_link_pk, p.band, p.match_score FROM social.sci_contact_projection p
                JOIN source s ON s.contact_link_pk=p.contact_link_pk
                WHERE p.owner_member_id=@owner_member_id
            ), upserted AS (
                INSERT INTO social.sci_contact_projection (
                    projection_id, owner_member_id, contact_link_pk, primary_venture_pk, lifecycle_state,
                    match_score, band, is_estimated, counts_in_sci, counts_in_potential, projection_state,
                    frozen_at, freeze_reason, layer_code, layer_ordinal, outcome_points, tie_strength,
                    reason_code, scorer_version, scoring_config_id, projection_version,
                    score_calculated_at, last_activity_at, as_of)
                SELECT 'scp_' || substr(md5(@owner_member_id || ':' || s.link_id),1,32), @owner_member_id,
                       s.contact_link_pk, @venture_pk, s.lifecycle_state, s.match_score, s.band, s.is_estimated,
                       s.contributes,
                       s.lifecycle_state<>'CONNECTED' AND s.band='NETWORK',
                       'ACTIVE', NULL, NULL,
                       CASE WHEN s.rolling_points>0 AND s.contributes THEN s.layer_code END,
                       CASE WHEN s.rolling_points>0 AND s.contributes THEN s.layer_ordinal END,
                       s.rolling_points, s.tie_strength,
                       CASE WHEN s.is_estimated THEN 'GENERAL_PROFILE_MATCH' ELSE 'PRIMARY_INTENT_MATCH' END,
                       @scorer_version, @scoring_config_id, s.current_projection_version,
                       s.scored_at, s.last_activity_at, CURRENT_TIMESTAMP
                FROM source s
                -- A removal or block after scoring owns its frozen history.
                WHERE s.lifecycle_state <> 'REMOVED' AND NOT s.is_blocked AND s.input_visible
                ON CONFLICT (owner_member_id, contact_link_pk) DO UPDATE SET
                    primary_venture_pk=EXCLUDED.primary_venture_pk, lifecycle_state=EXCLUDED.lifecycle_state,
                    match_score=EXCLUDED.match_score, band=EXCLUDED.band, is_estimated=EXCLUDED.is_estimated,
                    counts_in_sci=EXCLUDED.counts_in_sci, counts_in_potential=EXCLUDED.counts_in_potential,
                    projection_state=EXCLUDED.projection_state, frozen_at=EXCLUDED.frozen_at,
                    freeze_reason=EXCLUDED.freeze_reason, layer_code=EXCLUDED.layer_code,
                    layer_ordinal=EXCLUDED.layer_ordinal, outcome_points=EXCLUDED.outcome_points,
                    tie_strength=EXCLUDED.tie_strength, reason_code=EXCLUDED.reason_code,
                    scorer_version=EXCLUDED.scorer_version, scoring_config_id=EXCLUDED.scoring_config_id,
                    projection_version=EXCLUDED.projection_version, score_calculated_at=EXCLUDED.score_calculated_at,
                    last_activity_at=EXCLUDED.last_activity_at, as_of=EXCLUDED.as_of, updated_at=CURRENT_TIMESTAMP
                RETURNING contact_link_pk, projection_version, projection_state
            ), {promotion}
            band_changed AS (
            INSERT INTO social.sci_band_change (
                band_change_id, owner_member_id, contact_link_pk, cause_event_id,
                from_score, to_score, from_band, to_band, scorer_version, scoring_config_id, occurred_at)
            SELECT 'band_' || substr(md5(s.event_id),1,32), @owner_member_id, u.contact_link_pk, @cause_event_id,
                   p.match_score, s.match_score, p.band, s.band, @scorer_version, @scoring_config_id, CURRENT_TIMESTAMP
            FROM upserted u JOIN source s ON s.contact_link_pk=u.contact_link_pk LEFT JOIN previous p ON p.contact_link_pk=u.contact_link_pk
            WHERE p.band IS DISTINCT FROM s.band
            ON CONFLICT (band_change_id) DO NOTHING
            RETURNING band_change_id,owner_member_id,contact_link_pk,from_band,to_band
            ), waitlist_changed AS (
                SELECT b.*,l.link_id,CASE WHEN b.to_band='WAITLIST' THEN 'SCI_WAITLIST_ENTERED' ELSE 'SCI_WAITLIST_EXITED' END AS purpose
                FROM band_changed b JOIN social.contact_link l ON l.contact_link_pk=b.contact_link_pk
                JOIN upserted u ON u.contact_link_pk=b.contact_link_pk AND u.projection_state='ACTIVE'
                WHERE b.from_band='WAITLIST' OR b.to_band='WAITLIST'
            ), notified AS MATERIALIZED (
            SELECT notification.try_enqueue('not_'||substr(md5(w.band_change_id),1,32),w.owner_member_id,w.purpose,'IN_APP',
                'CONTACT_LINK',w.link_id,w.purpose,'waitlist:'||w.band_change_id,'GENERAL',NULL)
            FROM waitlist_changed w JOIN iam.member m ON m.member_id=w.owner_member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL
            WHERE EXISTS (SELECT 1 FROM notification.notification_policy p WHERE p.purpose_code=w.purpose
                AND p.channel='IN_APP' AND p.status='ACTIVE' AND p.effective_from<=CURRENT_TIMESTAMP
                AND (p.community_id IS NULL OR p.community_id=m.community_id)
                AND (p.effective_to IS NULL OR p.effective_to>CURRENT_TIMESTAMP))
            )
            SELECT count(*) FROM source CROSS JOIN (SELECT count(*) FROM notified) notifications
            """;

    private static async Task ProjectSummaryAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string ownerMemberId,string scorerVersion,string scoringConfigId,CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            WITH state AS (
                SELECT current_projection_version, projection_status FROM social.sci_member_state
                WHERE owner_member_id=@owner_member_id
            ), totals AS (
                SELECT count(*) FILTER (WHERE counts_in_sci)::int AS sci_count,
                       count(*) FILTER (WHERE band='NETWORK' AND NOT counts_in_sci)::int AS potential_count,
                       count(*) FILTER (WHERE band='WAITLIST')::int AS waitlist_count,
                       count(*) FILTER (WHERE band='REPOSITORY')::int AS repository_count,
                       count(*)::int AS total_contact_count,
                       count(*) FILTER (WHERE layer_ordinal=1)::int AS core_count
                FROM social.sci_contact_projection
                WHERE owner_member_id=@owner_member_id AND projection_state='ACTIVE'
            ), intent_count AS (
                SELECT count(*)::int AS value FROM nlp.venture_intent_set
                WHERE owner_member_id=@owner_member_id AND status IN ('ACTIVE','SUPERSEDED')
            )
            INSERT INTO social.sci_summary_projection (
                summary_id, owner_member_id, sci_count, potential_count, waitlist_count,
                repository_count, total_contact_count, core_count, month_change, intent_update_count,
                projection_status, projection_version, scorer_version, scoring_config_id, as_of)
            SELECT 'scs_' || substr(md5(@owner_member_id),1,32), @owner_member_id,
                   t.sci_count, t.potential_count, t.waitlist_count, t.repository_count,
                   t.total_contact_count, t.core_count, 0, i.value, s.projection_status,
                   s.current_projection_version, @scorer_version, @scoring_config_id, clock_timestamp()
            FROM state s CROSS JOIN totals t CROSS JOIN intent_count i
            ON CONFLICT (owner_member_id) DO UPDATE SET
                sci_count=EXCLUDED.sci_count, potential_count=EXCLUDED.potential_count,
                waitlist_count=EXCLUDED.waitlist_count, repository_count=EXCLUDED.repository_count,
                total_contact_count=EXCLUDED.total_contact_count, core_count=EXCLUDED.core_count,
                intent_update_count=EXCLUDED.intent_update_count, projection_status=EXCLUDED.projection_status,
                projection_version=EXCLUDED.projection_version, scorer_version=EXCLUDED.scorer_version,
                scoring_config_id=EXCLUDED.scoring_config_id, as_of=EXCLUDED.as_of, updated_at=CURRENT_TIMESTAMP
            """, connection, transaction);
        Add(command, "owner_member_id", ownerMemberId);
        Add(command, "scorer_version", scorerVersion);
        Add(command, "scoring_config_id", scoringConfigId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsureGoalAndMilestonesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string ownerMemberId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO social.sci_goal (goal_id, owner_member_id, goal_value, goal_sequence, goal_source, owner_type, product_config_id)
            SELECT 'goal_' || substr(md5(@owner_member_id || ':1'),1,32), @owner_member_id,
                   config.initial_goal_value, 1, 'SYSTEM', 'INDIVIDUAL', config.product_config_id
            FROM social.sci_product_config config
            WHERE config.status='ACTIVE'
              AND NOT EXISTS (SELECT 1 FROM social.sci_goal WHERE owner_member_id=@owner_member_id);

            WITH active_goal AS (
                SELECT sci_goal_pk, goal_value FROM social.sci_goal
                WHERE owner_member_id=@owner_member_id AND status='ACTIVE'
            ), current_sci AS (
                SELECT sci_count FROM social.sci_summary_projection WHERE owner_member_id=@owner_member_id
            ), reached(percent) AS (
                VALUES (25::smallint),(50::smallint),(75::smallint),(100::smallint)
            )
            , inserted AS (
            INSERT INTO social.sci_goal_milestone (milestone_id, sci_goal_pk, milestone_percent, reached_at)
            SELECT 'gsm_' || substr(md5(@owner_member_id || ':' || g.sci_goal_pk::text || ':' || r.percent::text),1,32),
                   g.sci_goal_pk, r.percent, CURRENT_TIMESTAMP
            FROM active_goal g CROSS JOIN current_sci s CROSS JOIN reached r
            WHERE s.sci_count * 100 >= g.goal_value * r.percent
            ON CONFLICT (sci_goal_pk, milestone_percent) DO NOTHING
            RETURNING milestone_id,milestone_percent)
            SELECT notification.try_enqueue(
                'not_'||substr(md5(milestone_id||':push'),1,32),@owner_member_id,'SCI_GOAL_MILESTONE','PUSH',
                'SCI_GOAL',milestone_id,'SCI_GOAL_MILESTONE_'||milestone_percent::text,
                'sci-goal-milestone:'||milestone_id,'GENERAL',NULL)
            FROM inserted
            """, connection, transaction);
        Add(command, "owner_member_id", ownerMemberId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ProjectReachOutAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string ownerMemberId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            DELETE FROM social.sci_reach_out_projection recommendation
            USING social.sci_member_state state
            WHERE recommendation.owner_member_id=@owner_member_id
              AND state.owner_member_id=recommendation.owner_member_id
              AND recommendation.projection_version=state.current_projection_version;

            WITH state AS (
                SELECT current_projection_version, reach_out_threshold
                FROM social.sci_member_state WHERE owner_member_id=@owner_member_id
            ), ranked AS (
                SELECT contact.contact_link_pk, contact.match_score,
                       LEAST(1::numeric, GREATEST(0::numeric,
                           contact.match_score::numeric / 100 * 0.70 + contact.tie_strength / 100 * 0.30)) AS relevance_score,
                       row_number() OVER (
                           ORDER BY (contact.match_score::numeric / 100 * 0.70 + contact.tie_strength / 100 * 0.30) DESC,
                                    contact.match_score DESC, contact.contact_link_pk) AS rank,
                       state.current_projection_version, state.reach_out_threshold
                FROM social.sci_contact_projection contact CROSS JOIN state
                JOIN social.contact_link link ON link.contact_link_pk=contact.contact_link_pk
                WHERE contact.owner_member_id=@owner_member_id
                  AND contact.projection_state='ACTIVE' AND contact.lifecycle_state='CONNECTED'
                  AND EXISTS (SELECT 1 FROM social.sci_active_connection live WHERE live.contact_link_pk=link.contact_link_pk)
                  AND contact.match_score >= state.reach_out_threshold
                  AND link.contact_member_id IS NOT NULL
            )
            INSERT INTO social.sci_reach_out_projection (
                recommendation_id, owner_member_id, contact_link_pk, projection_version,
                generated_at, reason_code, match_score, relevance_score, member_threshold,
                rank, status, expires_at)
            SELECT 'reach_' || substr(md5(@owner_member_id || ':' || current_projection_version::text || ':' || contact_link_pk::text),1,32),
                   @owner_member_id, contact_link_pk, current_projection_version, CURRENT_TIMESTAMP,
                   'QUIET_TIE', match_score, relevance_score, reach_out_threshold, rank, 'ACTIVE',
                   CURRENT_TIMESTAMP + interval '7 days'
            FROM ranked
            """, connection, transaction);
        Add(command, "owner_member_id", ownerMemberId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void Bind(NpgsqlCommand command, string eventId, SciLinkScoreChanged change)
    {
        Add(command, "event_id", eventId); Add(command, "cause_event_id", change.CauseEventId);
        Add(command, "owner_member_id", change.OwnerMemberId); Add(command, "link_id", change.LinkId);
        Add(command, "band", change.Band); Add(command, "scorer_version", change.ScorerVersion);
        Add(command, "scoring_config_id", change.ScoringConfigId);
        command.Parameters.AddWithValue("venture_pk", change.VenturePk);
        command.Parameters.AddWithValue("score", change.Score);
        command.Parameters.AddWithValue("is_estimated", change.IsEstimated);
    }

    private static void Add(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(name, NpgsqlDbType.Varchar).Value = value;
}
