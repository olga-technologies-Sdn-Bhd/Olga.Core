using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Olga.Core.Application;

namespace Olga.Core.Worker;

public sealed class ProductNotificationOutboxEventPublisher(
    IOutboxEventPublisher inner,
    NpgsqlDataSource dataSource) : IOutboxEventPublisher
{
    public async Task PublishAsync(ClaimedOutboxEvent outboxEvent, CancellationToken cancellationToken)
    {
        var type = NotificationEventType(outboxEvent.EventType);
        if (Handles(type)) await ProjectAsync(outboxEvent with { EventType = type }, cancellationToken);
        await inner.PublishAsync(outboxEvent, cancellationToken);
    }

    // social.accept_connection_request writes the dotted event. Preserve it for Service Bus.
    public static string NotificationEventType(string eventType) =>
        eventType == "connection.accepted" ? "ConnectionAccepted.v1" : eventType;

    private static bool Handles(string eventType) => eventType is
        "ConnectionRequestCreated.v1" or "ConnectionAccepted.v1" or "CommitAccepted.v1" or "RelationshipIntroductionRequested.v1" or
        "HostedEventInvited.v1" or "EventCancelled.v1" or "EventDetailsChanged.v1";

    private async Task ProjectAsync(ClaimedOutboxEvent value, CancellationToken ct)
    {
        if (value.EventType == "ConnectionRequestCreated.v1")
        {
            await using var db = await dataSource.OpenConnectionAsync(ct);
            await NotificationQueue.EnqueueRequestAsync(db, value.OutboxEventId, value.AggregateId, ct);
            return;
        }
        using var payload=JsonDocument.Parse(value.PayloadJson);
        var root=payload.RootElement;
        var purpose=value.EventType switch
        {
            "ConnectionAccepted.v1" or "CommitAccepted.v1" => "CONNECTION_ACCEPTED",
            "HostedEventInvited.v1" => "HOSTED_EVENT_INVITATION",
            "EventCancelled.v1" => "EVENT_CANCELLED",
            "EventDetailsChanged.v1" => "EVENT_DETAILS_CHANGED",
            _ => "INTRODUCTION_REQUEST"
        };
        var memberId=value.EventType switch
        {
            "CommitAccepted.v1" => Text(root,"sender_member_id"),
            "RelationshipIntroductionRequested.v1" => Text(root,"recipient_member_id"),
            "HostedEventInvited.v1" or "EventCancelled.v1" or "EventDetailsChanged.v1" => Text(root,"member_id"),
            _ => null
        };
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        if (value.EventType=="ConnectionAccepted.v1")
        {
            await using var find=new NpgsqlCommand("""
                SELECT request.sender_member_id, request.recipient_member_id,
                       request.context_id IS NULL AND (request.nearby_id IS NOT NULL OR request.match_result_id IS NOT NULL
                           OR COALESCE(request.note,'')='Met nearby on Ol-ga')
                FROM social.connection connection
                JOIN social.connection_request request ON request.connection_request_id=connection.accepted_request_id
                WHERE connection.connection_id=@resource_id
                """,connection);
            Add(find,"resource_id",value.AggregateId);
            string recipient;
            bool goLive;
            await using (var reader=await find.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) return;
                memberId=reader.GetString(0);
                recipient=reader.GetString(1);
                goLive=reader.GetBoolean(2);
            }
            if (goLive)
            {
                // One combined acceptance and note prompt per person, even on outbox replay.
                foreach (var owner in new[] { memberId, recipient })
                {
                    var key=$"meeting_now:{value.AggregateId}:{owner}";
                    await NotificationQueue.EnqueueAsync(connection,StableId("not",key),owner,ProductPush.MeetingConfirm,
                        "PUSH","CONNECTION",value.AggregateId,key,requireActiveMember:true,requirePolicy:true,ct);
                }
                return;
            }
        }
        if (string.IsNullOrWhiteSpace(memberId)) return;
        var attendeeChange = value.EventType is "EventCancelled.v1" or "EventDetailsChanged.v1";
        var dedupeKey = $"{purpose.ToLowerInvariant()}:{(attendeeChange ? value.OutboxEventId : value.AggregateId)}";
        var eventChange = ProductPush.EventChangePurposes.Contains(purpose);
        await NotificationQueue.EnqueueAsync(connection,StableId("not",value.OutboxEventId),memberId,purpose,eventChange ? "IN_APP" : "PUSH",
            value.AggregateType,value.AggregateId,dedupeKey,attendeeChange,requirePolicy:false,ct);
        // Event changes also go out as a push, once the database has a PUSH policy for them.
        if (eventChange)
            await NotificationQueue.EnqueueAsync(connection,StableId("not",value.OutboxEventId+":push"),memberId,purpose,"PUSH",
                value.AggregateType,value.AggregateId,dedupeKey+":push",requireActiveMember:true,requirePolicy:true,ct);
    }

    private static string? Text(JsonElement root,string name) => root.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    private static string StableId(string prefix,string value) => NotificationQueue.StableId(prefix,value);
    private static void Add(NpgsqlCommand command,string name,string value) => command.Parameters.Add(name,NpgsqlDbType.Varchar).Value=value;
}

// SQL shared by the push timers, the Go Live match push and delivery.
public static class PushSql
{
    // Eligible people at or above the push score in match request "req" whom the same member
    // wasn't shown in that context in the 12 hours before: only new people are worth a push.
    public const string NewMatchCount = """
        SELECT count(DISTINCT m.candidate_id)::int FROM nlp.nlp_match_result m
        WHERE m.request_id=req.request_id AND m.policy_status='ELIGIBLE' AND m.final_score >= @min_score
          AND NOT EXISTS (
              SELECT 1 FROM nlp.match_request prev
              JOIN nlp.nlp_match_result pm ON pm.request_id=prev.request_id AND pm.candidate_id=m.candidate_id AND pm.policy_status='ELIGIBLE'
              WHERE prev.requester_id=req.requester_id AND prev.context_id=req.context_id
                AND prev.created_at < req.created_at AND prev.created_at > req.created_at - interval '12 hours')
        """;

    // (member_id, commit_id): Commits accepted yesterday (local day) that the member
    // hasn't confirmed or denied meeting. Both sides of each connection.
    public const string MeetingsToConfirm = """
        SELECT i.owner_member_id AS member_id, i.commit_id, i.occurred_at AS connected_at
        FROM social.vw_relationship_interaction i
        WHERE i.active_connection AND i.commit_id IS NOT NULL AND i.own_decision IS NULL
          AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP
          AND i.occurred_at >= @morning_from AND i.occurred_at < @morning_to
        """;

    // Yesterday in local time (UTC+8), as UTC bounds for MeetingsToConfirm.
    public static (DateTimeOffset From, DateTimeOffset To) Yesterday(DateTimeOffset now)
    {
        var localToday = now.ToOffset(ProductPush.LocalOffset).Date;
        var to = new DateTimeOffset(localToday, ProductPush.LocalOffset);
        return (to.AddDays(-1), to);
    }

    public static void AddMorningWindow(NpgsqlCommand command, DateTimeOffset now)
    {
        var (from, to) = Yesterday(now);
        command.Parameters.Add("morning_from", NpgsqlDbType.TimestampTz).Value = from.UtcDateTime;
        command.Parameters.Add("morning_to", NpgsqlDbType.TimestampTz).Value = to.UtcDateTime;
    }
}

// Queues one notification through notification.try_enqueue, once per notification ID.
internal static class NotificationQueue
{
    public static string StableId(string prefix,string value) => $"{prefix}_{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32]}";

    // Resolve the recipient from the current request. A delayed retry must not announce
    // a request that was answered, expired, blocked or removed from the inbox.
    public static async Task EnqueueRequestAsync(NpgsqlConnection connection, string eventId, string requestId, CancellationToken ct)
    {
        // Outbox dispatch and recovery may run on different replicas.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@resource, 0))", connection, transaction))
        {
            gate.Parameters.AddWithValue("resource", "request-alert:" + requestId);
            await gate.ExecuteNonQueryAsync(ct);
        }
        await using var command = new NpgsqlCommand("""
            SELECT notification.try_enqueue(
                @notification_id, r.recipient_member_id, 'CONNECTION_REQUEST'::varchar, 'PUSH'::varchar,
                'CONNECTION_REQUEST'::varchar, r.connection_request_id, 'CONNECTION_REQUEST'::varchar,
                @dedupe_key, 'GENERAL'::varchar, NULL::numeric)
            FROM social.connection_request r
            JOIN iam.member recipient ON recipient.member_id = r.recipient_member_id
            JOIN iam.member sender ON sender.member_id = r.sender_member_id
            WHERE r.connection_request_id = @request_id AND r.status = 'PENDING'
              AND (r.context_id IS NULL OR r.context_id='SCI_INVITATION' OR EXISTS (SELECT 1 FROM event.event e WHERE e.event_id=r.context_id
                  AND e.status IN ('ACTIVE','PUBLISHED') AND e.ends_at>CURRENT_TIMESTAMP))
              AND r.expires_at > CURRENT_TIMESTAMP AND recipient.status = 'ACTIVE'
              AND recipient.deleted_at IS NULL AND sender.status='ACTIVE' AND sender.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM social.member_block b WHERE b.removed_at IS NULL
                  AND ((b.blocker_member_id = r.sender_member_id AND b.blocked_member_id = r.recipient_member_id)
                    OR (b.blocker_member_id = r.recipient_member_id AND b.blocked_member_id = r.sender_member_id)))
              AND NOT EXISTS (SELECT 1 FROM notification.notification n
                  WHERE n.notification_id = @notification_id OR (n.member_id = r.recipient_member_id
                    AND n.resource_id = r.connection_request_id AND n.purpose_code = 'CONNECTION_REQUEST' AND n.channel = 'PUSH'))
            """, connection, transaction);
        Add(command, "notification_id", StableId("not", eventId));
        Add(command, "request_id", requestId);
        Add(command, "dedupe_key", $"connection_request:{requestId}");
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // requirePolicy: skip quietly when the purpose has no ACTIVE policy on that channel
    // (try_enqueue would raise), so new push types switch on when the database adds them.
    public static async Task EnqueueAsync(NpgsqlConnection connection,string notificationId,string memberId,string purpose,string channel,
        string resourceType,string resourceId,string dedupeKey,bool requireActiveMember,bool requirePolicy,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("""
            SELECT CASE WHEN NOT EXISTS (
                SELECT 1 FROM notification.notification WHERE notification_id=@notification_id
            ) AND (NOT @attendee_change OR EXISTS (
                SELECT 1 FROM iam.member
                WHERE member_id=@member_id AND status='ACTIVE' AND deleted_at IS NULL
            )) AND (NOT @require_policy OR EXISTS (
                SELECT 1 FROM notification.notification_policy
                WHERE purpose_code=@purpose AND channel=@channel AND status='ACTIVE'
            )) THEN (
                SELECT count(*) FROM notification.try_enqueue(
                  @notification_id,@member_id,@purpose,@channel,@resource_type,@resource_id,@template_code,@dedupe_key,'GENERAL',NULL)
            ) END
            """,connection);
        Add(command,"notification_id",notificationId); Add(command,"member_id",memberId);
        Add(command,"purpose",purpose); Add(command,"resource_type",resourceType); Add(command,"resource_id",resourceId);
        command.Parameters.Add("attendee_change",NpgsqlDbType.Boolean).Value=requireActiveMember;
        command.Parameters.Add("require_policy",NpgsqlDbType.Boolean).Value=requirePolicy;
        Add(command,"channel",channel); Add(command,"template_code",purpose); Add(command,"dedupe_key",dedupeKey);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void Add(NpgsqlCommand command,string name,string value) => command.Parameters.Add(name,NpgsqlDbType.Varchar).Value=value;
}

// Every minute: event reminders ("starts in 30 min", "happening now"), "time to meet" after a Commit
// agreed for in 10 minutes, and the morning "did you meet…?". Each goes out once; nothing is queued
// until the database has the PUSH policy for it.
public sealed class ScheduledPushWorker(NpgsqlDataSource dataSource,TimeProvider timeProvider,ILogger<ScheduledPushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RecoverRequestAlertsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex,"Request recovery failed. The next pass retries."); }
            try
            {
                await QueueDueAsync(stoppingToken);
                await QueueMeetingTimeAsync(stoppingToken);
                await QueueMorningConfirmAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError(exception,"Scheduled push pass failed; the next pass retries."); }
            await Task.Delay(TimeSpan.FromMinutes(1),timeProvider,stoppingToken);
        }
    }

    internal static async Task QueueIntentRemindersAsync(NpgsqlDataSource dataSource, bool pushEnabled, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var lease = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended('olga_intent_reminders',0))",connection,transaction);
        if (await lease.ExecuteScalarAsync(ct) is not true) return;
        await using var command = new NpgsqlCommand("""
            SELECT ops.set_audit_context('olga_intent_reminders');
            WITH due AS MATERIALIZED (
                SELECT r.* FROM notification.vw_intent_reminder r
                WHERE (r.channel='IN_APP' OR @push) AND NOT EXISTS (SELECT 1 FROM notification.notification n WHERE n.notification_id=r.notification_id)
                ORDER BY r.notification_id LIMIT @take
            )
            SELECT count(*) FROM due d CROSS JOIN LATERAL notification.try_enqueue(
                d.notification_id::varchar,d.member_id,d.purpose_code::varchar,d.channel::varchar,
                'MEMBER',d.member_id,d.purpose_code::varchar,d.notification_id::varchar,'GENERAL',NULL) queued
            """,connection,transaction);
        command.Parameters.AddWithValue("push",pushEnabled);
        command.Parameters.AddWithValue("take",100);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // Continue past a failing row instead of repeatedly selecting the same first 50.
    private string recoveryAfter = "";

    // Repair missing alerts only. Do not republish the original integration event.
    private async Task RecoverRequestAlertsAsync(CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var missing = new List<(string EventId, string RequestId)>();
        await using (var command = new NpgsqlCommand("""
            SELECT o.outbox_event_id, o.aggregate_id
            FROM ops.outbox_event o
            JOIN social.connection_request r ON r.connection_request_id = o.aggregate_id
            WHERE o.event_type = 'ConnectionRequestCreated.v1' AND o.exhausted_at IS NOT NULL
              AND o.outbox_event_id > @after
              AND (r.context_id IS NULL OR r.context_id='SCI_INVITATION' OR EXISTS (SELECT 1 FROM event.event e WHERE e.event_id=r.context_id
                  AND e.status IN ('ACTIVE','PUBLISHED') AND e.ends_at>CURRENT_TIMESTAMP))
              AND r.status = 'PENDING' AND r.expires_at > CURRENT_TIMESTAMP
              AND EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id=r.recipient_member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL)
              AND EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id=r.sender_member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL)
              AND NOT EXISTS (SELECT 1 FROM social.member_block b WHERE b.removed_at IS NULL
                  AND ((b.blocker_member_id=r.sender_member_id AND b.blocked_member_id=r.recipient_member_id)
                    OR (b.blocker_member_id=r.recipient_member_id AND b.blocked_member_id=r.sender_member_id)))
              AND NOT EXISTS (SELECT 1 FROM notification.notification n
                  WHERE n.member_id = r.recipient_member_id AND n.purpose_code = 'CONNECTION_REQUEST'
                    AND n.resource_id = r.connection_request_id AND n.channel = 'PUSH')
            ORDER BY o.outbox_event_id LIMIT 50
            """, connection))
        {
            command.Parameters.Add("after", NpgsqlDbType.Varchar).Value = recoveryAfter;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) missing.Add((reader.GetString(0), reader.GetString(1)));
        }
        recoveryAfter = missing.Count == 50 ? missing[^1].EventId : "";
        foreach (var (eventId, requestId) in missing)
        {
            try { await NotificationQueue.EnqueueRequestAsync(connection, eventId, requestId, ct); }
            catch (PostgresException ex)
            {
                logger.LogWarning("Request alert recovery failed with SQLSTATE {SqlState}.", ex.SqlState);
            }
        }
    }

    // "Time to meet": Commits agreed for "in 10 minutes", to both people, 10 minutes after Accept.
    private async Task QueueMeetingTimeAsync(CancellationToken ct)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        var due=new List<(string MemberId,string CommitId)>();
        await using (var command=new NpgsqlCommand("""
            SELECT side.member_id, r.connection_request_id
            FROM social.connection_request r
            JOIN social.connection c ON c.accepted_request_id=r.connection_request_id OR c.connection_id=r.repeat_connection_id
            CROSS JOIN LATERAL (VALUES (c.member_low_id), (c.member_high_id)) AS side(member_id)
            WHERE c.status='ACTIVE' AND r.status='ACCEPTED'
              AND r.responded_at <= CURRENT_TIMESTAMP - @delay AND r.responded_at > CURRENT_TIMESTAMP - @delay - interval '10 minutes'
              AND r.note LIKE 'olga-plan:v1|%' AND split_part(split_part(r.note, E'\n', 1), '|', 4)='IN_10_MIN'
              AND NOT EXISTS (SELECT 1 FROM notification.notification n
                              WHERE n.member_id=side.member_id AND n.purpose_code=@purpose
                                AND ((n.resource_type='CONNECTION_REQUEST' AND n.resource_id=r.connection_request_id)
                                  OR (n.resource_type='CONNECTION' AND n.resource_id=c.connection_id AND c.accepted_request_id=r.connection_request_id)))
            LIMIT 500
            """,connection))
        {
            command.Parameters.Add("delay",NpgsqlDbType.Interval).Value=ProductPush.MeetingDelay;
            command.Parameters.Add("purpose",NpgsqlDbType.Varchar).Value=ProductPush.MeetingTime;
            await using var reader=await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) due.Add((reader.GetString(0),reader.GetString(1)));
        }
        foreach (var (memberId,commitId) in due)
            await TryQueueAsync(connection,ProductPush.MeetingTime,memberId,"CONNECTION_REQUEST",commitId,$"meeting_time:{commitId}:{memberId}",ct);
    }

    // "Did you meet…?": from 9am local, one push per member for yesterday's unconfirmed Commits.
    private async Task QueueMorningConfirmAsync(CancellationToken ct)
    {
        var now=timeProvider.GetUtcNow();
        if (now.ToOffset(ProductPush.LocalOffset).Hour is < ProductPush.MorningHour or >= ProductPush.MorningHour + 3) return;
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        var day=PushSql.Yesterday(now).From.ToString("yyyy-MM-dd");
        var due=new List<(string MemberId,string CommitId)>();
        await using (var command=new NpgsqlCommand($"""
            SELECT DISTINCT ON (due.member_id) due.member_id, due.commit_id
            FROM ({PushSql.MeetingsToConfirm}) due
            JOIN iam.member m ON m.member_id=due.member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL
            WHERE NOT EXISTS (SELECT 1 FROM notification.notification n WHERE n.member_id=due.member_id
                AND n.channel='PUSH' AND n.purpose_code='MEETING_CONFIRM' AND n.dedupe_key='meeting_confirm:'||@day||':'||due.member_id)
            ORDER BY due.member_id, due.connected_at DESC, due.commit_id DESC
            LIMIT 500
            """,connection))
        {
            PushSql.AddMorningWindow(command,now);
            command.Parameters.Add("day",NpgsqlDbType.Varchar).Value=day;
            await using var reader=await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) due.Add((reader.GetString(0),reader.GetString(1)));
        }
        foreach (var (memberId,commitId) in due)
            await TryQueueAsync(connection,ProductPush.MeetingConfirm,memberId,"CONNECTION_REQUEST",commitId,$"meeting_confirm:{day}:{memberId}",ct);

        due.Clear();
        await using (var command=new NpgsqlCommand($"""
            SELECT due.member_id,due.commit_id FROM ({PushSql.MeetingsToConfirm}) due
            JOIN iam.member m ON m.member_id=due.member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL
            WHERE NOT EXISTS (SELECT 1 FROM notification.notification n WHERE n.member_id=due.member_id
                AND n.channel='IN_APP' AND n.purpose_code='MEETING_CONFIRM' AND n.resource_id=due.commit_id)
            ORDER BY due.connected_at,due.commit_id,due.member_id LIMIT 500
            """,connection))
        {
            PushSql.AddMorningWindow(command,now);
            await using var reader=await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) due.Add((reader.GetString(0),reader.GetString(1)));
        }
        foreach (var (memberId,commitId) in due)
            await TryQueueAsync(connection,ProductPush.MeetingConfirm,memberId,"CONNECTION_REQUEST",commitId,$"meeting_confirm:in_app:{commitId}:{memberId}",ct,"IN_APP");
    }

    private async Task TryQueueAsync(NpgsqlConnection connection,string purpose,string memberId,string resourceType,string resourceId,string key,CancellationToken ct,string channel="PUSH")
    {
        try
        {
            await NotificationQueue.EnqueueAsync(connection,NotificationQueue.StableId("not",key),memberId,purpose,channel,resourceType,resourceId,key,
                requireActiveMember:true,requirePolicy:true,ct);
        }
        catch (PostgresException exception)
        {
            logger.LogWarning("{Purpose} push for one member was not queued ({SqlState}).",purpose,exception.SqlState);
        }
    }

    private async Task QueueDueAsync(CancellationToken ct)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        var due=new List<(string EventId,string MemberId,string Purpose)>();
        await using (var command=new NpgsqlCommand("""
            SELECT e.event_id, r.member_id,
                   CASE WHEN e.starts_at > CURRENT_TIMESTAMP THEN @reminder ELSE @started END AS purpose
            FROM event.event e
            JOIN event.event_registration r ON r.event_id=e.event_id AND r.status IN ('REGISTERED','CHECKED_IN')
            JOIN iam.member m ON m.member_id=r.member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL
            WHERE e.status IN ('PUBLISHED','ACTIVE')
              AND ((e.starts_at > CURRENT_TIMESTAMP + @cutoff AND e.starts_at <= CURRENT_TIMESTAMP + @lead)
                OR (e.starts_at <= CURRENT_TIMESTAMP AND e.starts_at > CURRENT_TIMESTAMP - @started_window AND e.ends_at > CURRENT_TIMESTAMP))
              AND EXISTS (SELECT 1 FROM notification.notification_policy p
                          WHERE p.purpose_code = CASE WHEN e.starts_at > CURRENT_TIMESTAMP THEN @reminder ELSE @started END
                            AND p.channel='PUSH' AND p.status='ACTIVE')
              AND NOT EXISTS (SELECT 1 FROM notification.notification n
                              WHERE n.member_id=r.member_id AND n.resource_id=e.event_id
                                AND n.purpose_code = CASE WHEN e.starts_at > CURRENT_TIMESTAMP THEN @reminder ELSE @started END)
            LIMIT 500
            """,connection))
        {
            command.Parameters.Add("reminder",NpgsqlDbType.Varchar).Value=ProductPush.EventReminder;
            command.Parameters.Add("started",NpgsqlDbType.Varchar).Value=ProductPush.EventStarted;
            command.Parameters.Add("cutoff",NpgsqlDbType.Interval).Value=ProductPush.ReminderCutoff;
            command.Parameters.Add("lead",NpgsqlDbType.Interval).Value=ProductPush.ReminderLead;
            command.Parameters.Add("started_window",NpgsqlDbType.Interval).Value=ProductPush.StartedWindow;
            await using var reader=await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) due.Add((reader.GetString(0),reader.GetString(1),reader.GetString(2)));
        }
        foreach (var (eventId,memberId,purpose) in due)
        {
            var key=$"{purpose.ToLowerInvariant()}:{eventId}:{memberId}";
            try
            {
                await NotificationQueue.EnqueueAsync(connection,NotificationQueue.StableId("not",key),memberId,purpose,"PUSH","EVENT",eventId,key,
                    requireActiveMember:true,requirePolicy:true,ct);
            }
            catch (PostgresException exception)
            {
                logger.LogWarning("Event reminder for one member was not queued ({SqlState}).",exception.SqlState);
            }
        }
    }
}

public sealed class ProductNotificationDeliveryWorker(
    NpgsqlDataSource dataSource,
    IPushSender sender,
    IIdentityProtector identityProtector,
    IChatPushStore chatPushStore,
    TimeProvider timeProvider,
    ILogger<ProductNotificationDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var work=await ClaimAsync(stoppingToken);
                if (work is null) { await Task.Delay(TimeSpan.FromSeconds(10),timeProvider,stoppingToken); continue; }
                if (work.Targets.Count > 0) await DeliverAsync(work,stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception,"Product notification delivery failed; the queued notification remains retryable.");
                await Task.Delay(TimeSpan.FromSeconds(10),timeProvider,stoppingToken);
            }
        }
    }

    private async Task<NotificationWork?> ClaimAsync(CancellationToken ct)
    {
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        string notificationId,purpose,resourceType,resourceId,memberId; short attemptCount,maxAttempts;
        await using (var command=new NpgsqlCommand("""
            SELECT notification.notification_id,notification.purpose_code,
                   COALESCE(notification.resource_type,'RESOURCE'),COALESCE(notification.resource_id,notification.notification_id),
                   notification.attempt_count,policy.max_attempts,notification.member_id
            FROM notification.notification
            JOIN notification.notification_policy policy ON policy.notification_policy_id=notification.notification_policy_id
            WHERE notification.channel='PUSH' AND notification.status='PENDING'
              AND notification.scheduled_at<=CURRENT_TIMESTAMP AND notification.expires_at>CURRENT_TIMESTAMP
              AND (notification.purpose_code NOT IN ('INTENT_MISSING','INTENT_REVIEW') OR EXISTS (
                  SELECT 1 FROM notification.vw_intent_reminder r WHERE r.notification_id=notification.notification_id))
              AND (notification.purpose_code<>'CONNECTION_REQUEST' OR EXISTS (
                  SELECT 1 FROM social.connection_request r
                  WHERE r.connection_request_id=notification.resource_id AND r.recipient_member_id=notification.member_id
                    AND (r.context_id IS NULL OR r.context_id='SCI_INVITATION' OR EXISTS (SELECT 1 FROM event.event e WHERE e.event_id=r.context_id
                        AND e.status IN ('ACTIVE','PUBLISHED') AND e.ends_at>CURRENT_TIMESTAMP))
                    AND r.status='PENDING' AND r.expires_at>CURRENT_TIMESTAMP
                    AND EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id=r.recipient_member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL)
                    AND EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id=r.sender_member_id AND m.status='ACTIVE' AND m.deleted_at IS NULL)
                    AND NOT EXISTS (SELECT 1 FROM social.member_block b WHERE b.removed_at IS NULL
                        AND ((b.blocker_member_id=r.sender_member_id AND b.blocked_member_id=r.recipient_member_id)
                          OR (b.blocker_member_id=r.recipient_member_id AND b.blocked_member_id=r.sender_member_id)))))
              AND (notification.purpose_code<>'MEETING_CONFIRM' OR EXISTS (
                  SELECT 1 FROM social.vw_relationship_interaction i
                  WHERE i.owner_member_id=notification.member_id AND i.active_connection AND i.commit_id IS NOT NULL
                    AND i.own_decision IS NULL AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP
                    AND ((notification.resource_type='CONNECTION'
                          -- A quiet-hours deferral must not overlap the next morning's reminder.
                          AND CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Kuala_Lumpur' <
                              (i.occurred_at AT TIME ZONE 'Asia/Kuala_Lumpur')::date + 1 + time '09:00'
                          AND EXISTS (SELECT 1 FROM social.connection origin WHERE origin.connection_id=notification.resource_id
                                      AND origin.accepted_request_id=i.commit_id AND origin.status='ACTIVE'))
                      OR (notification.resource_type='CONNECTION_REQUEST' AND
                          (i.occurred_at AT TIME ZONE 'Asia/Kuala_Lumpur')::date =
                          (notification.created_at AT TIME ZONE 'Asia/Kuala_Lumpur')::date - 1))))
              AND NOT EXISTS (SELECT 1 FROM notification.notification_delivery_attempt attempt
                  WHERE attempt.notification_id=notification.notification_id AND attempt.next_attempt_at>CURRENT_TIMESTAMP)
            ORDER BY notification.scheduled_at,notification.created_at
            FOR UPDATE OF notification SKIP LOCKED LIMIT 1
            """,connection,transaction))
        {
            await using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))
            {
                await reader.CloseAsync();
                await transaction.CommitAsync(ct);
                return null;
            }
            notificationId=reader.GetString(0);purpose=reader.GetString(1);resourceType=reader.GetString(2);resourceId=reader.GetString(3);
            attemptCount=reader.GetInt16(4);maxAttempts=reader.GetInt16(5);memberId=reader.GetString(6);
        }
        var targets=new List<NotificationTarget>();
        await using (var command=new NpgsqlCommand("""
            SELECT token.push_token_id,token.device_id,token.provider,token.token_ciphertext
            FROM notification.notification item
            JOIN iam.member_device device ON device.member_id=item.member_id AND device.status='ACTIVE'
            JOIN notification.push_token token ON token.device_id=device.device_id AND token.status='ACTIVE'
            WHERE item.notification_id=@notification_id
              AND NOT EXISTS (
                  SELECT 1 FROM notification.notification_delivery_attempt a
                  WHERE a.notification_id=item.notification_id AND a.push_token_id=token.push_token_id
                  GROUP BY a.push_token_id
                  HAVING count(*)>=@max_attempts OR bool_or(a.status IN ('ACCEPTED','DELIVERED') OR a.failure_code='TOKEN_INVALID'))
            ORDER BY token.push_token_id
            """,connection,transaction))
        {
            command.Parameters.AddWithValue("max_attempts",maxAttempts);
            Add(command,"notification_id",notificationId); await using var reader=await command.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct)) targets.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetFieldValue<byte[]>(3)));
        }
        if(targets.Count==0)
        {
            // A crashed worker may have recorded all device outcomes before the aggregate.
            // A new request without a registered device can still be delivered after registration.
            await using var finish=new NpgsqlCommand("""
                WITH outcome AS (
                    SELECT coalesce(bool_or(status IN ('ACCEPTED','DELIVERED')),false) AS delivered,
                           count(*)=0 AS no_attempts
                    FROM notification.notification_delivery_attempt WHERE notification_id=@notification_id
                )
                UPDATE notification.notification n SET
                  status=CASE WHEN o.delivered THEN 'DELIVERED' WHEN o.no_attempts AND n.purpose_code='CONNECTION_REQUEST'
                              THEN 'PENDING' ELSE 'FAILED' END,
                  scheduled_at=CASE WHEN o.no_attempts AND n.purpose_code='CONNECTION_REQUEST'
                                    THEN CURRENT_TIMESTAMP+interval '5 minutes' ELSE n.scheduled_at END,
                  failure_code=CASE WHEN o.delivered THEN NULL WHEN o.no_attempts THEN 'NO_ACTIVE_DEVICE' ELSE 'PROVIDER_FAILED' END,
                  delivered_at=CASE WHEN o.delivered THEN coalesce(n.delivered_at,CURRENT_TIMESTAMP) ELSE n.delivered_at END,
                  updated_at=CURRENT_TIMESTAMP
                FROM outcome o WHERE n.notification_id=@notification_id
                """,connection,transaction);
            Add(finish,"notification_id",notificationId);
            await finish.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
            return new(notificationId,purpose,resourceType,resourceId,memberId,maxAttempts,targets,new Dictionary<long,long>());
        }
        var attemptIds=new List<(long TokenId,long AttemptId)>();
        for(var index=0;index<targets.Count;index++)
        {
            await using var attempt=new NpgsqlCommand("""
                INSERT INTO notification.notification_delivery_attempt(notification_id,attempt_number,provider,push_token_id,status,next_attempt_at)
                VALUES(@notification_id,@attempt_number,@provider,@push_token_id,'STARTED',CURRENT_TIMESTAMP+interval '2 minutes')
                RETURNING delivery_attempt_id
                """,connection,transaction);
            Add(attempt,"notification_id",notificationId);attempt.Parameters.AddWithValue("attempt_number",(short)(attemptCount+index+1));
            Add(attempt,"provider",targets[index].Provider);attempt.Parameters.AddWithValue("push_token_id",targets[index].PushTokenId);
            attemptIds.Add((targets[index].PushTokenId,(long)(await attempt.ExecuteScalarAsync(ct)??0L)));
        }
        await using (var update=new NpgsqlCommand("UPDATE notification.notification SET attempt_count=attempt_count+@count,updated_at=CURRENT_TIMESTAMP WHERE notification_id=@notification_id",connection,transaction))
        { update.Parameters.AddWithValue("count",(short)targets.Count);Add(update,"notification_id",notificationId);await update.ExecuteNonQueryAsync(ct); }
        await transaction.CommitAsync(ct);
        return new(notificationId,purpose,resourceType,resourceId,memberId,maxAttempts,targets,attemptIds.ToDictionary(x=>x.TokenId,x=>x.AttemptId));
    }

    private async Task DeliverAsync(NotificationWork work,CancellationToken ct)
    {
        PushContent? content=null;
        foreach(var target in work.Targets)
        {
            PushResult result;
            try
            {
                var token=identityProtector.Unprotect(target.DeviceId,target.Provider,target.TokenCiphertext);
                result=await sender.SendAsync(target.Provider,token,content??=await ContentAsync(work,ct),ct);
            }
            catch(CryptographicException)
            {
                // Usually this Worker's IdentityProtection key differs from the API's, which would make every
                // device look broken: logged, and the device kept.
                logger.LogWarning("{Purpose} push token {PushTokenId} could not be decrypted; check IdentityProtection:MasterKeyBase64 matches the API",work.Purpose,target.PushTokenId);
                result=PushResult.Failed;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException or TimeoutException or OperationCanceledException))
            {
                logger.LogWarning("Transient provider error for {Purpose}: {ErrorType}", work.Purpose, ex.GetType().Name);
                result=PushResult.Failed;
            }
            await RecordAttemptAsync(work.AttemptIds[target.PushTokenId],result,ct);
            if(result==PushResult.Delivered) await chatPushStore.RecordResultAsync(target.PushTokenId,true,ct);
            else if(result==PushResult.TokenInvalid) await chatPushStore.RecordResultAsync(target.PushTokenId,false,ct);
        }
        await using var command=dataSource.CreateCommand("""
            WITH devices AS (
                SELECT push_token_id, count(*) AS attempts,
                       bool_or(status IN ('ACCEPTED','DELIVERED')) AS delivered,
                       bool_or(coalesce(failure_code='TOKEN_INVALID',false)) AS invalid
                FROM notification.notification_delivery_attempt
                WHERE notification_id=@notification_id GROUP BY push_token_id
            ), outcome AS (
                SELECT bool_or(delivered) AS sent,
                       bool_or(NOT delivered AND NOT invalid AND attempts < @max_attempts) AS retry
                FROM devices
            )
            UPDATE notification.notification n SET
              status=CASE WHEN o.retry THEN 'PENDING' WHEN o.sent THEN 'DELIVERED' ELSE 'FAILED' END,
              sent_at=CASE WHEN o.sent THEN COALESCE(n.sent_at,CURRENT_TIMESTAMP) ELSE n.sent_at END,
              delivered_at=CASE WHEN o.sent THEN COALESCE(n.delivered_at,CURRENT_TIMESTAMP) ELSE n.delivered_at END,
              failure_code=CASE WHEN NOT o.retry AND NOT o.sent THEN 'PROVIDER_FAILED' ELSE NULL END,
              updated_at=CURRENT_TIMESTAMP
            FROM outcome o WHERE n.notification_id=@notification_id AND n.status='PENDING'
            """);
        command.Parameters.AddWithValue("max_attempts",work.MaxAttempts);Add(command,"notification_id",work.NotificationId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private async Task RecordAttemptAsync(long attemptId,PushResult result,CancellationToken ct)
    {
        await using var command=dataSource.CreateCommand("""
            UPDATE notification.notification_delivery_attempt SET
              status=CASE WHEN @delivered THEN 'DELIVERED' ELSE 'FAILED' END,
              acknowledged_at=CURRENT_TIMESTAMP,next_attempt_at=CASE WHEN @delivered THEN NULL ELSE CURRENT_TIMESTAMP+interval '1 minute' END,
              failure_code=CASE WHEN @delivered THEN NULL WHEN @invalid THEN 'TOKEN_INVALID' ELSE 'PROVIDER_FAILED' END
            WHERE delivery_attempt_id=@attempt_id
            """);
        command.Parameters.AddWithValue("delivered",result==PushResult.Delivered);command.Parameters.AddWithValue("invalid",result==PushResult.TokenInvalid);
        command.Parameters.AddWithValue("attempt_id",attemptId);await command.ExecuteNonQueryAsync(ct);
    }

    private async Task<PushContent> ContentAsync(NotificationWork work,CancellationToken ct)
    {
        if (work.Purpose is "INTENT_MISSING" or "INTENT_REVIEW")
            return ProductPush.Content(work.Purpose,work.ResourceType,work.ResourceId,new(),timeProvider.GetUtcNow());
        ProductPushFacts facts;
        try { facts=await FactsAsync(work,ct); }
        catch (Exception exception) when (exception is NpgsqlException or InvalidCastException)
        {
            // The push still goes out, with the general wording.
            logger.LogWarning("Push details lookup failed for {Purpose}; sending the general wording.",work.Purpose);
            facts=new();
        }
        return ProductPush.Content(work.Purpose,work.ResourceType,work.ResourceId,facts,timeProvider.GetUtcNow());
    }

    // Names and the event behind one notification; empty when the resource is gone.
    // Every query returns: member_id, member name, event_id, event name, venue, starts_at,
    // request_id, conversation_id, count, Commit plan "when".
    private async Task<ProductPushFacts> FactsAsync(NotificationWork work,CancellationToken ct)
    {
        const string plan="NULLIF(split_part(split_part(r.note, E'\\n', 1), '|', 4), '')";
        var sql=work.Purpose switch
        {
            "CONNECTION_REQUEST" => $"""
                SELECT r.sender_member_id, p.display_name, e.event_id, e.name, NULL::text, NULL::timestamptz, r.connection_request_id, NULL::text, NULL::int, NULL::text
                FROM social.connection_request r
                LEFT JOIN core.member_profile p ON p.member_id=r.sender_member_id
                LEFT JOIN event.event e ON e.event_id=r.context_id
                WHERE r.connection_request_id=@id
                """,
            "CONNECTION_ACCEPTED" => $"""
                SELECT r.recipient_member_id, p.display_name, e.event_id, e.name, NULL::text, NULL::timestamptz, r.connection_request_id, cv.conversation_id, NULL::int,
                       CASE WHEN r.note LIKE 'olga-plan:v1|%' THEN {plan} END
                FROM social.connection_request r
                JOIN social.connection c ON c.accepted_request_id=r.connection_request_id OR c.connection_id=r.repeat_connection_id
                LEFT JOIN core.member_profile p ON p.member_id=r.recipient_member_id
                LEFT JOIN event.event e ON e.event_id=r.context_id
                LEFT JOIN chat.conversation cv ON cv.connection_id=c.connection_id
                WHERE (@resource_type='CONNECTION_REQUEST' AND r.connection_request_id=@id)
                   OR (@resource_type='CONNECTION' AND c.connection_id=@id AND c.accepted_request_id=r.connection_request_id)
                LIMIT 1
                """,
            ProductPush.MeetingTime => """
                SELECT other.member_id, p.display_name, e.event_id, e.name, NULL::text, NULL::timestamptz, r.connection_request_id, cv.conversation_id,
                       NULL::int,
                       NULL::text
                FROM social.connection_request r
                JOIN social.connection c ON c.accepted_request_id=r.connection_request_id OR c.connection_id=r.repeat_connection_id
                CROSS JOIN LATERAL (SELECT CASE WHEN c.member_low_id=@member THEN c.member_high_id ELSE c.member_low_id END AS member_id) other
                LEFT JOIN core.member_profile p ON p.member_id=other.member_id
                LEFT JOIN event.event e ON e.event_id=r.context_id
                LEFT JOIN chat.conversation cv ON cv.connection_id=c.connection_id
                WHERE (@resource_type='CONNECTION_REQUEST' AND r.connection_request_id=@id)
                   OR (@resource_type='CONNECTION' AND c.connection_id=@id AND c.accepted_request_id=r.connection_request_id)
                LIMIT 1
                """,
            ProductPush.MeetingConfirm when work.ResourceType=="CONNECTION" => """
                SELECT i.contact_member_id, p.display_name, NULL::text, NULL::text, NULL::text, NULL::timestamptz,
                       i.commit_id, NULL::text, 1, NULL::text
                FROM social.connection c
                JOIN social.vw_relationship_interaction i ON i.commit_id=c.accepted_request_id
                LEFT JOIN core.member_profile p ON p.member_id=i.contact_member_id
                WHERE c.connection_id=@id AND c.status='ACTIVE' AND i.owner_member_id=@member AND i.active_connection
                  AND i.own_decision IS NULL AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP
                """,
            ProductPush.MeetingConfirm => $"""
                SELECT i.contact_member_id, p.display_name, i.event_id, i.event_name, NULL::text, NULL::timestamptz,
                       i.commit_id, cv.conversation_id, (SELECT count(*)::int FROM ({PushSql.MeetingsToConfirm}) due WHERE due.member_id=@member), NULL::text
                FROM social.vw_relationship_interaction i
                LEFT JOIN core.member_profile p ON p.member_id=i.contact_member_id
                LEFT JOIN social.connection c ON c.member_low_id=LEAST(i.owner_member_id,i.contact_member_id)
                    AND c.member_high_id=GREATEST(i.owner_member_id,i.contact_member_id) AND c.status='ACTIVE'
                LEFT JOIN chat.conversation cv ON cv.connection_id=c.connection_id
                WHERE i.owner_member_id=@member AND i.commit_id IS NOT NULL AND i.active_connection
                  AND i.own_decision IS NULL AND i.status IN ('PENDING','DENIED') AND i.confirmation_due_at>CURRENT_TIMESTAMP
                  AND i.occurred_at>=@morning_from AND i.occurred_at<@morning_to
                ORDER BY (i.commit_id=@id) DESC,i.occurred_at DESC,i.commit_id DESC LIMIT 1
                """,
            ProductPush.Match => $"""
                SELECT NULL::text, NULL::text, e.event_id, e.name, NULL::text, NULL::timestamptz, NULL::text, NULL::text,
                       ({PushSql.NewMatchCount}), NULL::text
                FROM nlp.match_request req
                LEFT JOIN event.event e ON e.event_id=req.context_id
                WHERE req.request_id=@id
                """,
            "HOSTED_EVENT_INVITATION" or "EVENT_CANCELLED" or "EVENT_DETAILS_CHANGED" or ProductPush.EventReminder or ProductPush.EventStarted => """
                SELECT e.host_member_id, p.display_name, e.event_id, e.name, COALESCE(v.name, e.custom_venue_text), e.starts_at, NULL::text, NULL::text, NULL::int, NULL::text
                FROM event.event e
                LEFT JOIN event.venue v ON v.venue_id=e.venue_id
                LEFT JOIN core.member_profile p ON p.member_id=e.host_member_id
                WHERE e.event_id=@id
                """,
            _ => null
        };
        if (sql is null) return new();
        await using var command=dataSource.CreateCommand(sql);
        Add(command,"id",work.ResourceId);
        Add(command,"resource_type",work.ResourceType);
        Add(command,"member",work.MemberId);
        PushSql.AddMorningWindow(command,timeProvider.GetUtcNow());
        command.Parameters.Add("min_score",NpgsqlDbType.Numeric).Value=ProductPush.MatchPushMinScore;
        await using var reader=await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return new();
        string? Get(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        // For event pushes the person is the host, named only on an invitation.
        var person=work.Purpose is not ("HOSTED_EVENT_INVITATION" or "EVENT_CANCELLED" or "EVENT_DETAILS_CHANGED" or ProductPush.EventReminder or ProductPush.EventStarted)
            || work.Purpose=="HOSTED_EVENT_INVITATION";
        return new(
            MemberId: person ? Get(0) : null,
            MemberName: person ? Get(1) : null,
            EventId: Get(2),
            EventName: Get(3),
            VenueName: Get(4),
            StartsAt: reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            RequestId: Get(6),
            ConversationId: Get(7),
            Count: reader.IsDBNull(8) ? null : reader.GetInt32(8),
            PlanWhen: Get(9));
    }

    private static void Add(NpgsqlCommand command,string name,string value)=>command.Parameters.Add(name,NpgsqlDbType.Varchar).Value=value;
    private sealed record NotificationTarget(long PushTokenId,string DeviceId,string Provider,byte[] TokenCiphertext);
    private sealed record NotificationWork(string NotificationId,string Purpose,string ResourceType,string ResourceId,string MemberId,short MaxAttempts,
        IReadOnlyList<NotificationTarget> Targets,IReadOnlyDictionary<long,long> AttemptIds);
}
