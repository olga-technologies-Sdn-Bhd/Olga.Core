using System.Data;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed partial class NpgsqlSocialCapitalRepository
{
    private const string InteractionColumns = """
        i.interaction_id, i.contact_member_id, i.contact_name, i.outcome_id, i.commit_id, i.event_id,
        i.event_name, i.outcome_type,
        CASE WHEN i.status='PENDING' AND i.confirmation_due_at<=CURRENT_TIMESTAMP THEN 'EXPIRED'
             WHEN i.status='VERIFIED' AND i.valid_until<=CURRENT_TIMESTAMP THEN 'EXPIRED'
             ELSE i.status END,
        i.occurred_at, i.confirmation_due_at, i.verified_at,
        i.valid_until, i.own_decision, i.meeting_result_code, i.result_type,
        (i.active_connection AND i.commit_id IS NOT NULL AND i.own_decision IS NULL
            AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP), i.row_version
        """;

    private const string InteractionSource = """
        SELECT interaction.*, p.display_name AS contact_name
        FROM social.vw_relationship_interaction interaction
        LEFT JOIN core.member_profile p ON p.member_id=interaction.contact_member_id
        WHERE interaction.owner_member_id=@member_id AND interaction.active_connection
        """;

    public async Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId,
        bool pendingOnly, string? cursor, int limit, CancellationToken ct)
    {
        var (afterDate, afterId) = DecodeNotificationCursor(cursor, "RELATIONSHIP_INTERACTION_CURSOR_INVALID");
        await using var command = dataSource.CreateCommand($"""
            SELECT {InteractionColumns}
            FROM ({InteractionSource}) i
            WHERE (@contact_member_id IS NULL OR i.contact_member_id=@contact_member_id)
              AND (NOT @pending_only OR (i.commit_id IS NOT NULL AND i.own_decision IS NULL
                  AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP))
              AND (@after_date IS NULL OR (i.occurred_at,i.interaction_id)<(@after_date,@after_id))
            ORDER BY i.occurred_at DESC, i.interaction_id DESC LIMIT @take
            """);
        Add(command,"member_id",memberId); Add(command,"contact_member_id",contactMemberId);
        command.Parameters.AddWithValue("pending_only",pendingOnly);
        command.Parameters.Add("after_date",NpgsqlDbType.TimestampTz).Value=afterDate is null ? DBNull.Value : afterDate.Value;
        Add(command,"after_id",afterId);
        command.Parameters.AddWithValue("take",limit+1);
        var rows = new List<RelationshipInteractionResponse>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) rows.Add(ReadInteraction(reader,0));
        var page = rows.Take(limit).ToArray();
        RelationshipInteractionResponse? latest = null;
        if (contactMemberId is not null && !pendingOnly && afterDate is null)
        {
            latest = rows.FirstOrDefault(x => x.OutcomeType == "MEETING" && x.Status == "VERIFIED");
            // Keep the history cursor independent of an older confirmed meeting.
            if (latest is null && rows.Count > limit)
            {
                await using var meeting = dataSource.CreateCommand($"""
                    SELECT {InteractionColumns}
                    FROM ({InteractionSource}) i
                    WHERE i.contact_member_id=@contact_member_id AND i.outcome_type='MEETING'
                      AND i.status='VERIFIED' AND (i.valid_until IS NULL OR i.valid_until>CURRENT_TIMESTAMP)
                    ORDER BY i.occurred_at DESC, i.interaction_id DESC LIMIT 1
                    """);
                Add(meeting,"member_id",memberId); Add(meeting,"contact_member_id",contactMemberId);
                await using var reader = await meeting.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct)) latest = ReadInteraction(reader,0);
            }
        }
        return new(page,rows.Count>limit ? EncodeNotificationCursor(page[^1].OccurredAt,page[^1].InteractionId) : null,latest);
    }

    public async Task<RelationshipInteractionResponse?> GetMeetingAsync(string memberId, string commitId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await ReadMeetingAsync(connection,null,memberId,commitId,ct);
    }

    public async Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId,
        MeetingResponseRequest request, string idempotencyKey, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginAuditedTransactionAsync(IsolationLevel.ReadCommitted,ct);

        // Both participants serialize on the accepted Commit before looking up or creating its one outcome.
        await using (var claim = new NpgsqlCommand("""
            SELECT r.connection_request_id
            FROM social.connection_request r
            LEFT JOIN event.event e ON e.event_id=r.context_id
            JOIN social.connection c ON c.member_low_id=LEAST(r.sender_member_id,r.recipient_member_id)
              AND c.member_high_id=GREATEST(r.sender_member_id,r.recipient_member_id) AND c.status='ACTIVE'
            WHERE r.connection_request_id=@commit_id AND r.status='ACCEPTED' AND r.responded_at IS NOT NULL
              AND (e.event_id IS NOT NULL OR (r.context_id IS NULL AND c.accepted_request_id=r.connection_request_id
                   AND (r.nearby_id IS NOT NULL OR r.match_result_id IS NOT NULL OR r.note='Met nearby on Ol-ga')))
              AND @member_id IN (r.sender_member_id,r.recipient_member_id)
              AND EXISTS (SELECT 1 FROM social.contact_link link WHERE link.owner_member_id=@member_id
                          AND link.contact_member_id=CASE WHEN r.sender_member_id=@member_id THEN r.recipient_member_id ELSE r.sender_member_id END
                          AND link.connection_id=c.connection_id AND link.lifecycle_state='CONNECTED')
              AND NOT EXISTS (SELECT 1 FROM social.member_block b WHERE b.removed_at IS NULL AND
                  ((b.blocker_member_id=r.sender_member_id AND b.blocked_member_id=r.recipient_member_id) OR
                   (b.blocker_member_id=r.recipient_member_id AND b.blocked_member_id=r.sender_member_id)))
            FOR UPDATE OF r,c
            """,connection,transaction))
        {
            Add(claim,"commit_id",commitId); Add(claim,"member_id",memberId);
            if (await claim.ExecuteScalarAsync(ct) is null) throw new DomainException("MEETING_NOT_FOUND",404);
        }
        var interaction = await ReadMeetingAsync(connection,transaction,memberId,commitId,ct)
            ?? throw new DomainException("MEETING_NOT_FOUND",404);
        if (interaction.OutcomeId is null)
        {
            if (!interaction.CanRespond) throw new DomainException("RELATIONSHIP_OUTCOME_NOT_PENDING",409);
            await using var create = new NpgsqlCommand("""
                INSERT INTO social.relationship_outcome (outcome_id,outcome_type,status,initiated_by_member_id,
                    occurred_at,confirmation_due_at,source_commit_id)
                SELECT @outcome_id,'MEETING','PENDING',@member_id,r.responded_at,r.responded_at+interval '7 days',r.connection_request_id
                FROM social.connection_request r WHERE r.connection_request_id=@commit_id;

                INSERT INTO social.relationship_outcome_party (relationship_outcome_pk,member_id,party_role)
                SELECT o.relationship_outcome_pk,party.member_id,party.party_role
                FROM social.relationship_outcome o
                CROSS JOIN (VALUES (@member_id::varchar,'INITIATOR'::varchar),(@contact_member_id::varchar,'PARTICIPANT'::varchar)) party(member_id,party_role)
                WHERE o.outcome_id=@outcome_id
                """,connection,transaction);
            Add(create,"outcome_id",interaction.InteractionId); Add(create,"commit_id",commitId);
            Add(create,"member_id",memberId); Add(create,"contact_member_id",interaction.ContactMemberId);
            await create.ExecuteNonQueryAsync(ct);
        }
        await DecideOutcomeAsync(connection,transaction,memberId,interaction.OutcomeId ?? interaction.InteractionId,
            new RelationshipOutcomeDecisionRequest(request.Decision),idempotencyKey,request,ct);
        var response = await ReadMeetingAsync(connection,transaction,memberId,commitId,ct)
            ?? throw new DomainException("MEETING_NOT_FOUND",404);
        await transaction.CommitAsync(ct);
        return response;
    }

    private static async Task<RelationshipInteractionResponse?> ReadMeetingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string memberId, string commitId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT {InteractionColumns} FROM ({InteractionSource}) i WHERE i.commit_id=@commit_id LIMIT 1
            """,connection,transaction);
        Add(command,"member_id",memberId); Add(command,"commit_id",commitId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadInteraction(reader,0) : null;
    }

    private static RelationshipInteractionResponse ReadInteraction(NpgsqlDataReader reader, int offset) => new(
        reader.GetString(offset),reader.GetString(offset+1),NullableString(reader,offset+2),NullableString(reader,offset+3),
        NullableString(reader,offset+4),NullableString(reader,offset+5),NullableString(reader,offset+6),reader.GetString(offset+7),
        reader.GetString(offset+8),reader.GetFieldValue<DateTimeOffset>(offset+9),reader.GetFieldValue<DateTimeOffset>(offset+10),
        reader.IsDBNull(offset+11)?null:reader.GetFieldValue<DateTimeOffset>(offset+11),
        reader.IsDBNull(offset+12)?null:reader.GetFieldValue<DateTimeOffset>(offset+12),NullableString(reader,offset+13),
        NullableString(reader,offset+14),NullableString(reader,offset+15),reader.GetBoolean(offset+16),
        reader.IsDBNull(offset+17)?null:$"\"{reader.GetInt64(offset+17):x}\"");
}
