using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IEventAuthoringService
{
    Task<IReadOnlyList<AdminEventResponse>> GetHostedEventsAsync(string communityId, string memberId, CancellationToken ct);
    Task<AdminEventResponse> GetEventAsync(string communityId, string eventId, CancellationToken ct);
    Task<AdminEventResponse> CreateMemberEventAsync(string memberId, AdminEventCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<AdminEventResponse> UpdateEventAsync(string communityId, string eventId, AdminEventUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<AdminEventResponse> PublishEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct);
    Task<AdminEventResponse> CancelEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct);
}

public interface IAdminEventService
{
    Task<AdminPage<AdminEventResponse>> PageEventsAsync(string communityId, string? status, string? search, string? cursor, int? limit, CancellationToken ct);
    Task<AdminEventResponse> ReopenEmptyEventAsync(string communityId, string eventId, AdminEventReopenRequest request, string? ifMatch, string actorId, string correlationId, CancellationToken ct);
    Task<AdminEventResponse> CancelEventWithReasonAsync(string communityId, string eventId, string? reason, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminEventResponse>> GetEventsAsync(string communityId, string? status, CancellationToken ct);
    Task<AdminEventResponse> GetEventAsync(string communityId, string eventId, CancellationToken ct);
    Task<AdminEventResponse> CreateEventAsync(string communityId, AdminEventCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<AdminEventResponse> UpdateEventAsync(string communityId, string eventId, AdminEventUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<AdminEventResponse> PublishEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct);
    Task<AdminEventResponse> CancelEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct);
    Task<AdminEventResponse> UpdateMatchingPolicyAsync(string communityId, string eventId, AdminEventMatchingPolicyUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminAttendeeResponse>> GetAttendeesAsync(string communityId, string eventId, CancellationToken ct);
    Task<EventStaffSummaryResponse> GetEventStaffSummaryAsync(string communityId, string eventId, CancellationToken ct);
    Task<RegistrationResponse> CheckInAsync(string communityId, string eventId, string memberId, string actorId, string correlationId, CancellationToken ct);
    Task<AdminEventResponse> UpdateEventAsync(string eventId, AdminEventUpdateRequest request, CancellationToken ct);
    Task<AdminEventResponse> PublishEventAsync(string eventId, CancellationToken ct);
    Task<AdminEventResponse> CancelEventAsync(string eventId, CancellationToken ct);
    Task<AdminEventResponse> UpdateMatchingPolicyAsync(string eventId, AdminEventMatchingPolicyUpdateRequest request, CancellationToken ct);
    Task<IReadOnlyList<AdminAttendeeResponse>> GetAttendeesAsync(string eventId, CancellationToken ct);
    // What the venue QR code holds, for members to check themselves in.
    Task<AdminEventCheckInQrResponse> GetCheckInQrAsync(string eventId, CancellationToken ct);
    Task<AdminEventCheckInQrResponse> GetCommunityCheckInQrAsync(string communityId, string eventId, CancellationToken ct);
    // Partner report: registrations, check-ins, no-shows, Commits, connections and NLP matches.
    Task<AdminEventReportResponse> GetReportAsync(string eventId, CancellationToken ct);
    Task<AdminEventReportResponse> GetReportAsync(string communityId, string eventId, CancellationToken ct);
    // Who is live now, soonest to expire first.
    Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string communityId, string eventId, CancellationToken ct);
    Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string eventId, CancellationToken ct);
    // Same effect as the member stopping Live Mode.
    Task EndLiveSessionAsync(string communityId, string eventId, string memberId, CancellationToken ct, string? expectedSessionId = null);
    Task<IReadOnlyList<AdminVenueResponse>> GetVenuesAsync(string communityId, CancellationToken ct);
    VenueOverlapResponse CheckVenueOverlap(string communityId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId);
    Task<AdminVenueResponse> UpdateVenueAsync(string communityId, string venueId, AdminVenueUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<AdminVenueResponse> CreateVenueAsync(string communityId, AdminVenueCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<IReadOnlyList<VenuePackageResponse>> GetVenuePackagesAsync(string communityId, string? venueId, CancellationToken ct);
    Task<VenuePackageResponse> GetVenuePackageAsync(string communityId, string venuePackageId, CancellationToken ct);
    Task<VenuePackageResponse> CreateVenuePackageAsync(string communityId, AdminVenuePackageCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<VenuePackageResponse> UpdateVenuePackageAsync(string communityId, string venuePackageId, AdminVenuePackageUpdateRequest request, string? ifMatch, CancellationToken ct);
}

public sealed class AdminEventService(ICoreStore store, IIdentityProtector? identityProtector = null) : IAdminEventService, IEventAuthoringService
{
    public const string LegacyEventCommunityId = "olga";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly string[] EventStatuses = ["DRAFT", "PUBLISHED", "ACTIVE", "COMPLETED", "CANCELLED"];

    // Test/in-process compatibility only. HTTP admin routes always supply an authorized community.
    public Task<IReadOnlyList<AdminEventResponse>> GetEventsAsync(string? status, CancellationToken ct) => GetEventsAsync("olga", status, ct);
    public Task<AdminEventResponse> GetEventAsync(string eventId, CancellationToken ct) => GetEventAsync("olga", eventId, ct);
    public Task<AdminEventResponse> UpdateEventAsync(string eventId, AdminEventUpdateRequest request, CancellationToken ct) => UpdateEventAsync("olga", eventId, request, ct);
    public Task<AdminEventResponse> PublishEventAsync(string eventId, CancellationToken ct) => PublishEventAsync("olga", eventId, ct);
    public Task<AdminEventResponse> CancelEventAsync(string eventId, CancellationToken ct) => CancelEventAsync("olga", eventId, ct);
    public Task<AdminEventResponse> UpdateMatchingPolicyAsync(string eventId, AdminEventMatchingPolicyUpdateRequest request, CancellationToken ct) => UpdateMatchingPolicyAsync("olga", eventId, request, ct);
    public Task<IReadOnlyList<AdminAttendeeResponse>> GetAttendeesAsync(string eventId, CancellationToken ct) => GetAttendeesAsync("olga", eventId, ct);
    public Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string eventId, CancellationToken ct) => GetLiveSessionsAsync(LegacyEventCommunityId, eventId, ct);
    public Task EndLiveSessionAsync(string eventId, string memberId, CancellationToken ct) => EndLiveSessionAsync("olga", eventId, memberId, ct);
    public Task<IReadOnlyList<AdminVenueResponse>> GetVenuesAsync(CancellationToken ct) => GetVenuesAsync("olga", ct);
    public Task<AdminVenueResponse> CreateVenueAsync(AdminVenueCreateRequest request, string idempotencyKey, CancellationToken ct) => CreateVenueAsync("olga", request, idempotencyKey, ct);

    public Task<AdminEventResponse> UpdateEventAsync(string communityId, string eventId, AdminEventUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        RequireVersion(ifMatch, FindEvent(communityId, eventId).RowVersion);
        return UpdateEventAsync(communityId, eventId, request, ct);
    }

    public Task<AdminEventResponse> PublishEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct)
    {
        RequireVersion(ifMatch, FindEvent(communityId, eventId).RowVersion);
        return PublishEventAsync(communityId, eventId, ct);
    }

    public Task<AdminEventResponse> CancelEventAsync(string communityId, string eventId, string? ifMatch, CancellationToken ct)
    {
        RequireVersion(ifMatch, FindEvent(communityId, eventId).RowVersion);
        return CancelEventAsync(communityId, eventId, ct);
    }

    public Task<AdminEventResponse> CancelEventWithReasonAsync(string communityId, string eventId, string? reason, string? ifMatch, CancellationToken ct)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            throw new DomainException("EVENT_CANCELLATION_REASON_INVALID");
        RequireVersion(ifMatch, FindEvent(communityId, eventId).RowVersion);
        return CancelEventCoreAsync(communityId, eventId, reason, ct);
    }

    public Task<AdminEventResponse> UpdateMatchingPolicyAsync(string communityId, string eventId, AdminEventMatchingPolicyUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        RequireVersion(ifMatch, FindEvent(communityId, eventId).RowVersion);
        return UpdateMatchingPolicyAsync(communityId, eventId, request, ct);
    }

    public Task<IReadOnlyList<AdminEventResponse>> GetEventsAsync(string communityId, string? status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (status is not null && !EventStatuses.Contains(status)) throw new DomainException("EVENT_STATUS_INVALID");
        var events = store.Events.Where(x => x.CommunityId == communityId && (status == null || x.Status == status)).OrderByDescending(x => x.StartsAt).ToArray();
        return Task.FromResult(MapAll(events));
    }

    public Task<AdminPage<AdminEventResponse>> PageEventsAsync(string communityId, string? status, string? search, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        status = string.IsNullOrEmpty(status) ? null : status;
        if (status is not null && status is not ("UPCOMING" or "LIVE") && !EventStatuses.Contains(status)) throw new DomainException("EVENT_STATUS_INVALID");
        var term = search?.Trim().ToLowerInvariant() ?? "";
        if (term.Length > 250) throw new DomainException("SEARCH_INVALID");
        var scope = AdminService.PageScope(status is "UPCOMING" or "LIVE" or "DRAFT" or "COMPLETED" or "CANCELLED"
            ? "events-lifecycle" : "events", communityId, status, term);
        var after = AdminService.ParseCursor(cursor, scope);
        var size = AdminService.PageSize(limit);
        var now = DateTimeOffset.UtcNow;
        var query = store.Events.Where(x => x.CommunityId == communityId);
        if (status == "UPCOMING") query = query.Where(x => (x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.StartsAt > now);
        else if (status == "LIVE") query = query.Where(x => (x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.StartsAt <= now && x.EndsAt > now);
        else if (status == "COMPLETED") query = query.Where(x => x.Status == "COMPLETED" ||
            ((x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.EndsAt <= now));
        else if (status is "PUBLISHED" or "ACTIVE") query = query.Where(x => x.Status == status && x.EndsAt > now);
        else if (status is not null) query = query.Where(x => x.Status == status);
        if (term.Length != 0) query = query.Where(x => x.Name.ToLower().Contains(term) || store.Venues.Any(v =>
            v.VenueId == x.VenueId && v.Name.ToLower().Contains(term)));
        var timeline = query.Select(x => new
        {
            Event = x,
            Time = status == "COMPLETED" ? x.EndsAt : status == "CANCELLED" ? x.UpdatedAt : status == "DRAFT" ? x.CreatedAt : x.StartsAt
        });
        var ascending = status == "UPCOMING";
        if (after is not null)
            timeline = timeline.Where(x => ascending
                ? x.Time > after.Time || (x.Time == after.Time && string.Compare(x.Event.EventId, after.Id) > 0)
                : x.Time < after.Time || (x.Time == after.Time && string.Compare(x.Event.EventId, after.Id) < 0));
        var ordered = ascending ? timeline.OrderBy(x => x.Time).ThenBy(x => x.Event.EventId)
            : timeline.OrderByDescending(x => x.Time).ThenByDescending(x => x.Event.EventId);
        var rows = ordered.Take(size + 1).ToArray();
        var mapped = MapAll(rows.Take(size).Select(x => x.Event).ToArray()).ToDictionary(x => x.EventId);
        return Task.FromResult(AdminService.BuildPage(rows, size, scope, x => x.Time, x => x.Event.EventId, x => mapped[x.Event.EventId]));
    }

    public Task<AdminEventResponse> GetEventAsync(string communityId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(MapAll([FindEvent(communityId, eventId)])[0]);
    }

    public async Task<AdminEventResponse> CreateEventAsync(string communityId, AdminEventCreateRequest request, string idempotencyKey, CancellationToken ct)
        => await CreateEventAsync(communityId, request, idempotencyKey, "admin.event.create", communityId, request.HostMemberId is null ? "ADMIN" : "MEMBER", request.HostMemberId, ct);

    public Task<IReadOnlyList<AdminEventResponse>> GetHostedEventsAsync(string communityId, string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(MapAll(store.Events.Where(x => x.CommunityId == communityId && x.HostMemberId == memberId && x.Origin == "MEMBER")
            .OrderByDescending(x => x.StartsAt).ToArray()));
    }

    public async Task<AdminEventResponse> CreateMemberEventAsync(string memberId, AdminEventCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        var communityId = store.Accounts.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.DeletedAt == null).Select(x => x.CommunityId).SingleOrDefault()
            ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
        return await CreateEventAsync(communityId, request, idempotencyKey, "member.hosted_event.create", memberId, "MEMBER", memberId, ct);
    }

    private async Task<AdminEventResponse> CreateEventAsync(string communityId, AdminEventCreateRequest request, string idempotencyKey, string scope, string actorId, string origin, string? hostMemberId, CancellationToken ct)
    {
        // Preserve replay compatibility with admin requests created before the hosting fields existed.
        var legacyAdminRequest = scope == "admin.event.create" && request is
            { HostMemberId: null, Capacity: null, MinAttendees: null, Theme: null, VenuePackageId: null, CustomVenueText: null };
        var requestJson = legacyAdminRequest
            ? JsonSerializer.Serialize(new { request.Name, request.StartsAt, request.EndsAt, request.Description, request.VenueId, request.LiveModeEnabled, request.Publish }, JsonOptions)
            : JsonSerializer.Serialize(request, JsonOptions);
        var requestHash = Hash(scope, actorId, requestJson);
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == actorId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return MapAll([store.Events.SingleOrDefault(x => x.EventId == replay.ResponseRef && x.CommunityId == communityId)
                ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409)])[0];
        }
        // Event ID is derived from the idempotency key so a retried create returns the original event.
        var idScope = scope == "admin.event.create" ? "event.create" : scope;
        var eventId = $"evt_{Hash(idScope, actorId, idempotencyKey)[..32]}";
        var existing = store.Events.SingleOrDefault(x => x.EventId == eventId);
        if (existing is not null)
        {
            if (existing.CommunityId != communityId) throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409);
            return MapAll([existing])[0];
        }
        Validate(communityId, request.Name, request.Description, request.StartsAt, request.EndsAt, request.VenueId, request.Capacity, request.MinAttendees, request.Theme, request.VenuePackageId, request.CustomVenueText);
        if (request.Publish && request.EndsAt <= DateTimeOffset.UtcNow) throw new DomainException("EVENT_ALREADY_ENDED", 409);
        if (hostMemberId is not null && !store.Accounts.Any(x => x.MemberId == hostMemberId && x.CommunityId == communityId && x.Status == "ACTIVE" && x.DeletedAt == null)) throw new DomainException("EVENT_HOST_NOT_FOUND", 404);

        var row = new EventRecord
        {
            EventId = eventId,
            CommunityId = communityId,
            HostMemberId = hostMemberId,
            Origin = origin,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            StartsAt = request.StartsAt,
            EndsAt = request.EndsAt,
            VenueId = request.VenueId,
            Capacity = request.Capacity,
            MinAttendees = request.MinAttendees,
            Theme = request.Theme?.Trim(),
            VenuePackageId = request.VenuePackageId,
            CustomVenueText = request.CustomVenueText?.Trim(),
            LiveModeEnabled = request.LiveModeEnabled,
            Status = request.Publish ? "PUBLISHED" : "DRAFT"
        };
        store.Add(row);
        store.Add(new IdempotencyRecord { Scope = scope, ActorId = actorId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = 201, ResponseRef = eventId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
        AddChange(row);
        await store.SaveAsync(ct);
        // Saved separately: the policy references the event row.
        if (request.Publish && EventMatchingPolicies.EnsureDefault(store, row.EventId, DateTimeOffset.UtcNow)) await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    public async Task<AdminEventResponse> UpdateEventAsync(string communityId, string eventId, AdminEventUpdateRequest request, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status is "COMPLETED" or "CANCELLED") throw new DomainException("EVENT_NOT_EDITABLE", 409);
        if (row.Status is ("PUBLISHED" or "ACTIVE") && row.EndsAt <= DateTimeOffset.UtcNow)
            throw new DomainException("EVENT_ALREADY_ENDED", 409);
        Validate(communityId, request.Name, request.Description, request.StartsAt, request.EndsAt, request.VenueId, request.Capacity, request.MinAttendees, request.Theme, request.VenuePackageId, request.CustomVenueText,
            row.VenueId == request.VenueId && row.VenuePackageId == request.VenuePackageId && row.Capacity == request.Capacity, row.VenueId == request.VenueId);
        if (request.Capacity is { } capacity && row.Capacity != capacity &&
            store.Registrations.Count(x => x.EventId == eventId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN")) > capacity)
            throw new DomainException("EVENT_CAPACITY_BELOW_CONFIRMED", 409);
        var attendeeDetailsChanged = row.Status is ("PUBLISHED" or "ACTIVE") &&
            (row.StartsAt != request.StartsAt || row.EndsAt != request.EndsAt || row.VenueId != request.VenueId ||
             row.CustomVenueText != request.CustomVenueText?.Trim());
        row.Name = request.Name.Trim();
        row.Description = request.Description?.Trim();
        row.StartsAt = request.StartsAt;
        row.EndsAt = request.EndsAt;
        row.VenueId = request.VenueId;
        row.Capacity = request.Capacity;
        row.MinAttendees = request.MinAttendees;
        row.Theme = request.Theme?.Trim();
        row.VenuePackageId = request.VenuePackageId;
        row.CustomVenueText = request.CustomVenueText?.Trim();
        if (row.LiveModeEnabled && !request.LiveModeEnabled)
        {
            foreach (var session in store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE").ToArray())
            {
                session.Status = "DISABLED";
                session.UpdatedAt = DateTimeOffset.UtcNow;
                session.RevokedAt = session.UpdatedAt;
                store.Add(new SyncChange { CommunityId = row.CommunityId, MemberScopeId = session.MemberId, ResourceType = "LIVE_MODE", ResourceId = eventId, ChangeType = "DELETE" });
                store.Add(new OutboxEvent { AggregateType = "LIVE_MODE", AggregateId = session.SessionId, EventType = "LiveModeChanged.v1",
                    PayloadJson = JsonSerializer.Serialize(new { session_id = session.SessionId, event_id = eventId, member_id = session.MemberId, session.Status, ended_by = "ADMIN" }, JsonOptions) });
            }
        }
        row.LiveModeEnabled = request.LiveModeEnabled;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        AddChange(row);
        if (attendeeDetailsChanged) QueueAttendeeNotifications(row, "EventDetailsChanged.v1");
        await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    public async Task CompleteDueEventAsync(string communityId, string eventId, DateTimeOffset now, CancellationToken ct)
    {
        await store.RunEventWriteAsync("event-write:" + eventId, null, async () =>
        {
            var row = store.Events.SingleOrDefault(x => x.EventId == eventId && x.CommunityId == communityId);
            if (row is null || row.Status is not ("PUBLISHED" or "ACTIVE") || row.EndsAt > now) return false;

            row.Status = "COMPLETED";
            row.UpdatedAt = now;
            store.Add(new AuditEvent
            {
                ActorType = "SYSTEM",
                ActorId = "event-completion",
                CommunityId = communityId,
                Action = "EVENT_COMPLETED",
                ResourceType = "EVENT",
                ResourceId = eventId,
                CorrelationId = $"event-completion:{Guid.NewGuid():N}",
                OccurredAt = now
            });
            foreach (var session in store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE").ToArray())
            {
                session.Status = "EXPIRED";
                session.UpdatedAt = now;
            }
            AddChange(row);
            await store.SaveAsync(ct);
            return true;
        }, ct);
    }

    public async Task<AdminEventResponse> PublishEventAsync(string communityId, string eventId, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status == "PUBLISHED") return MapAll([row])[0];
        if (row.Status != "DRAFT") throw new DomainException("EVENT_STATE_CONFLICT", 409);
        if (row.EndsAt <= DateTimeOffset.UtcNow) throw new DomainException("EVENT_ALREADY_ENDED", 409);
        row.Status = "PUBLISHED";
        row.UpdatedAt = DateTimeOffset.UtcNow;
        AddChange(row);
        EventMatchingPolicies.EnsureDefault(store, row.EventId, row.UpdatedAt);
        await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    public Task<AdminEventResponse> CancelEventAsync(string communityId, string eventId, CancellationToken ct) =>
        CancelEventCoreAsync(communityId, eventId, null, ct);

    public async Task<AdminEventResponse> ReopenEmptyEventAsync(string communityId, string eventId, AdminEventReopenRequest request,
        string? ifMatch, string actorId, string correlationId, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        RequireVersion(ifMatch, row.RowVersion);
        if (row.Status is not ("COMPLETED" or "CANCELLED")) throw new DomainException("EVENT_STATE_CONFLICT", 409);
        if (store.Registrations.Any(x => x.EventId == eventId) || store.LiveSessions.Any(x => x.EventId == eventId))
            throw new DomainException("EVENT_HAS_ATTENDANCE_HISTORY", 409);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500) throw new DomainException("EVENT_REOPEN_REASON_INVALID");
        var now = DateTimeOffset.UtcNow;
        if (request.StartsAt <= now || request.EndsAt <= request.StartsAt) throw new DomainException("EVENT_TIME_RANGE_INVALID");

        store.Add(new AuditEvent
        {
            ActorId = actorId, CommunityId = communityId, Action = "EVENT_REOPENED_AS_DRAFT",
            ResourceType = "EVENT", ResourceId = eventId, CorrelationId = correlationId, OccurredAt = now,
            MetadataJson = JsonSerializer.Serialize(new
            {
                reason, previous_status = row.Status, previous_starts_at = row.StartsAt, previous_ends_at = row.EndsAt,
                previous_cancellation_reason = row.CancellationReason
            }, JsonOptions)
        });
        row.Status = "DRAFT";
        row.StartsAt = request.StartsAt;
        row.EndsAt = request.EndsAt;
        row.CancellationReason = null;
        row.UpdatedAt = now;
        await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    private async Task<AdminEventResponse> CancelEventCoreAsync(string communityId, string eventId, string? reason, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status == "CANCELLED") return MapAll([row])[0];
        if (row.Status == "COMPLETED") throw new DomainException("EVENT_STATE_CONFLICT", 409);
        if (row.Status is ("PUBLISHED" or "ACTIVE") && row.EndsAt <= DateTimeOffset.UtcNow)
            throw new DomainException("EVENT_ALREADY_ENDED", 409);
        var wasDraft = row.Status == "DRAFT";
        var now = DateTimeOffset.UtcNow;
        row.Status = "CANCELLED";
        row.CancellationReason = reason;
        row.UpdatedAt = now;
        // Nobody can stay live at a cancelled event.
        foreach (var session in store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE").ToArray())
        {
            session.Status = "DISABLED";
            session.RevokedAt = now;
            session.UpdatedAt = now;
        }
        if (!wasDraft)
        {
            AddChange(row);
            QueueAttendeeNotifications(row, "EventCancelled.v1");
        }
        await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    public async Task<AdminEventResponse> UpdateMatchingPolicyAsync(string communityId, string eventId, AdminEventMatchingPolicyUpdateRequest request, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status is not ("PUBLISHED" or "ACTIVE")) throw new DomainException("EVENT_STATE_CONFLICT", 409);
        if (row.EndsAt <= DateTimeOffset.UtcNow) throw new DomainException("EVENT_ALREADY_ENDED", 409);
        var policy = store.MatchingPolicies
            .Where(x => x.EventId == eventId && x.Status == "ACTIVE")
            .OrderByDescending(x => x.PolicyVersion)
            .FirstOrDefault();
        if (policy is null)
        {
            EventMatchingPolicies.EnsureDefault(store, eventId, DateTimeOffset.UtcNow);
            await store.SaveAsync(ct);
            policy = store.MatchingPolicies.Single(x => x.EventId == eventId && x.Status == "ACTIVE");
        }
        if (policy.CheckInRequired != request.CheckInRequired)
        {
            policy.CheckInRequired = request.CheckInRequired;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            AddChange(row);
            await store.SaveAsync(ct);
        }
        return MapAll([row])[0];
    }

    public Task<IReadOnlyList<AdminAttendeeResponse>> GetAttendeesAsync(string communityId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var registrations = store.Registrations.Where(x => x.EventId == eventId).OrderByDescending(x => x.RegisteredAt).ToArray();
        var memberIds = registrations.Select(x => x.MemberId).ToArray();
        var profiles = store.Profiles.Where(x => memberIds.Contains(x.MemberId)).ToDictionary(x => x.MemberId);
        var live = store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE" && x.ActiveUntil > now).Select(x => x.MemberId).ToHashSet();
        IReadOnlyList<AdminAttendeeResponse> result = registrations.Select(x =>
        {
            var p = profiles.GetValueOrDefault(x.MemberId);
            return new AdminAttendeeResponse(x.MemberId, p?.DisplayName ?? x.MemberId, p?.Headline, x.Status, x.RegisteredAt, x.CheckedInAt, live.Contains(x.MemberId),
                EventCheckIn.Attendance(evt, x, now) == "NO_SHOW");
        }).ToArray();
        return Task.FromResult(result);
    }

    public Task<EventStaffSummaryResponse> GetEventStaffSummaryAsync(string communityId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var counts = store.Registrations.Where(row => row.EventId == eventId)
            .GroupBy(row => row.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionary(group => group.Status, group => group.Count);
        var checkedIn = counts.GetValueOrDefault("CHECKED_IN");
        var live = store.LiveSessions.Where(row => row.EventId == eventId && row.Status == "ACTIVE" && row.ActiveUntil > now)
            .Select(row => row.MemberId).Distinct().Count();
        return Task.FromResult(new EventStaffSummaryResponse(
            eventId, evt.Name, counts.GetValueOrDefault("REGISTERED") + checkedIn, checkedIn, live));
    }

    public async Task<RegistrationResponse> CheckInAsync(string communityId, string eventId, string memberId, string actorId, string correlationId, CancellationToken ct)
    {
        var evt = FindEvent(communityId, eventId);
        if (evt.Status is not ("PUBLISHED" or "ACTIVE")) throw new DomainException("EVENT_STATE_CONFLICT", 409);
        var row = store.Registrations.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId)
            ?? throw new DomainException("EVENT_REGISTRATION_NOT_FOUND", 404);
        if (row.Status == "CHECKED_IN") return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
        if (row.Status != "REGISTERED") throw new DomainException("EVENT_REGISTRATION_STATE_CONFLICT", 409);

        MarkCheckedIn(store, evt, row);
        store.Add(new AuditEvent
        {
            ActorId = actorId,
            CommunityId = evt.CommunityId,
            Action = "EVENT_ATTENDEE_CHECKED_IN",
            ResourceType = "EVENT",
            ResourceId = eventId,
            CorrelationId = correlationId,
            OccurredAt = row.UpdatedAt
        });
        await store.SaveAsync(ct);
        return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
    }

    // Shared by the admin check-in and the member's own QR check-in; the caller saves.
    internal static void MarkCheckedIn(ICoreStore store, EventRecord evt, EventRegistration row)
    {
        var eventId = evt.EventId;
        var memberId = row.MemberId;
        var now = DateTimeOffset.UtcNow;
        row.Status = "CHECKED_IN";
        row.CheckedInAt = now;
        row.UpdatedAt = now;
        store.Add(new SyncChange
        {
            CommunityId = evt.CommunityId,
            MemberScopeId = memberId,
            ResourceType = "EVENT_REGISTRATION",
            ResourceId = eventId,
            ChangeType = "UPSERT",
            PayloadJson = JsonSerializer.Serialize(new { event_id = eventId, status = row.Status, checked_in_at = row.CheckedInAt }, JsonOptions)
        });
        store.Add(new OutboxEvent
        {
            AggregateType = "EVENT_REGISTRATION",
            AggregateId = AggregateKey(eventId, memberId),
            EventType = "EventRegistrationChanged.v1",
            PayloadJson = JsonSerializer.Serialize(new { event_id = eventId, member_id = memberId, status = row.Status, checked_in_at = row.CheckedInAt }, JsonOptions)
        });
    }

    public Task<AdminEventCheckInQrResponse> GetCheckInQrAsync(string eventId, CancellationToken ct)
        => ReadCheckInQr(LegacyEventCommunityId, eventId, false, ct);

    public Task<AdminEventCheckInQrResponse> GetCommunityCheckInQrAsync(string communityId, string eventId, CancellationToken ct)
        => ReadCheckInQr(communityId, eventId, true, ct);

    private Task<AdminEventCheckInQrResponse> ReadCheckInQr(string communityId, string eventId, bool requireOpenEvent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = FindEvent(communityId, eventId);
        if (requireOpenEvent && (evt.Status is not ("PUBLISHED" or "ACTIVE") || evt.EndsAt <= DateTimeOffset.UtcNow))
            throw new DomainException("EVENT_STATE_CONFLICT", 409);
        var protector = identityProtector ?? throw new InvalidOperationException("Check-in QR codes need the identity protector.");
        var token = protector.EventCheckInToken(evt.EventId);
        return Task.FromResult(new AdminEventCheckInQrResponse(evt.EventId, token, EventCheckIn.QrPayload(evt.EventId, token), EventCheckIn.OpensAt(evt), evt.EndsAt));
    }

    public Task<AdminEventReportResponse> GetReportAsync(string eventId, CancellationToken ct) =>
        GetReportAsync(LegacyEventCommunityId, eventId, ct);

    public async Task<AdminEventReportResponse> GetReportAsync(string communityId, string eventId, CancellationToken ct)
    {
        var evt = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var registrations = store.Registrations.Where(x => x.EventId == eventId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"))
            .OrderBy(x => x.RegisteredAt).ToArray();
        var memberIds = registrations.Select(x => x.MemberId).ToArray();
        var profiles = store.Profiles.Where(x => memberIds.Contains(x.MemberId)).ToDictionary(x => x.MemberId);
        // Commits are the event's connection requests; a connection is made when one of them is accepted.
        var commits = store.ConnectionRequests.Where(x => x.ContextId == eventId).Select(x => new { x.RequestId, x.SenderMemberId, x.RecipientMemberId }).ToArray();
        var commitIds = commits.Select(x => x.RequestId).ToArray();
        var acceptedIds = store.Connections.Where(x => commitIds.Contains(x.AcceptedRequestId)).Select(x => x.AcceptedRequestId).ToHashSet();
        var made = commits.Where(x => acceptedIds.Contains(x.RequestId)).ToArray();
        var pairs = await store.GetEventMatchPairsAsync(eventId, ct);

        var attendees = registrations.Select(x =>
        {
            var p = profiles.GetValueOrDefault(x.MemberId);
            return new AdminEventReportAttendee(x.MemberId, p?.DisplayName, p?.Headline, EventCheckIn.Attendance(evt, x, now), x.RegisteredAt, x.CheckedInAt,
                commits.Count(c => c.SenderMemberId == x.MemberId), commits.Count(c => c.RecipientMemberId == x.MemberId),
                made.Count(c => c.SenderMemberId == x.MemberId || c.RecipientMemberId == x.MemberId),
                pairs?.Count(m => m.RequesterId == x.MemberId || m.CandidateId == x.MemberId));
        }).ToArray();
        return new(evt.EventId, evt.Name, evt.StartsAt, evt.EndsAt, evt.EndsAt <= now, registrations.Length,
            attendees.Count(x => x.Attendance == "CHECKED_IN"), attendees.Count(x => x.Attendance == "NO_SHOW"),
            commits.Length, made.Length, pairs?.Count, now, attendees);
    }

    public Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string communityId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var sessions = store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE" && x.ActiveUntil > now).OrderBy(x => x.ActiveUntil).ToArray();
        var memberIds = sessions.Select(x => x.MemberId).ToArray();
        var names = store.Profiles.Where(x => memberIds.Contains(x.MemberId)).ToDictionary(x => x.MemberId, x => x.DisplayName);
        IReadOnlyList<AdminLiveSessionResponse> result = sessions
            .Select(x => new AdminLiveSessionResponse(x.MemberId, string.IsNullOrWhiteSpace(names.GetValueOrDefault(x.MemberId)) ? null : names[x.MemberId], x.SessionId, x.StartedAt, x.ActiveUntil))
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task EndLiveSessionAsync(string communityId, string eventId, string memberId, CancellationToken ct, string? expectedSessionId = null)
    {
        var evt = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var session = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE" && x.ActiveUntil > now)
            ?? throw new DomainException("LIVE_MODE_NOT_ACTIVE", 404);
        if (expectedSessionId is not null && session.SessionId != expectedSessionId)
            throw new DomainException("LIVE_SESSION_CHANGED", 409);
        // Mirrors CoreService.StopLiveModeAsync so the app sees exactly what a member-ended session looks like.
        session.Status = "DISABLED"; session.RevokedAt = now;
        store.Add(new SyncChange { CommunityId = evt.CommunityId, MemberScopeId = memberId, ResourceType = "LIVE_MODE", ResourceId = eventId, ChangeType = "DELETE" });
        store.Add(new OutboxEvent
        {
            AggregateType = "LIVE_MODE",
            AggregateId = session.SessionId,
            EventType = "LiveModeChanged.v1",
            PayloadJson = JsonSerializer.Serialize(new { session_id = session.SessionId, event_id = eventId, member_id = memberId, session.Status, ended_by = "ADMIN" }, JsonOptions)
        });
        await store.SaveAsync(ct);
    }

    public VenueOverlapResponse CheckVenueOverlap(string communityId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId) =>
        CheckVenueOverlap(store, communityId, venueId, startsAt, endsAt, eventId);

    internal static VenueOverlapResponse CheckVenueOverlap(ICoreStore store, string communityId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId)
    {
        if (endsAt <= startsAt) throw new DomainException("EVENT_TIME_RANGE_INVALID");
        if (!store.Venues.Any(x => x.VenueId == venueId && x.Status == "ACTIVE" &&
            (x.CommunityId == communityId || x.Availability == "PLATFORM" ||
             store.Events.Any(e => e.EventId == eventId && e.CommunityId == communityId && e.VenueId == venueId))))
            throw new DomainException("VENUE_NOT_FOUND", 404);
        return new(store.Events.Any(e => e.VenueId == venueId &&
            (e.Status == "PUBLISHED" || e.Status == "ACTIVE") &&
            e.StartsAt < endsAt && e.EndsAt > startsAt &&
            (e.EventId != eventId || e.CommunityId != communityId)));
    }

    public Task<IReadOnlyList<AdminVenueResponse>> GetVenuesAsync(string communityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<AdminVenueResponse> result = store.Venues.Where(x => x.CommunityId == communityId || x.Availability == "PLATFORM" || store.Events.Any(e => e.CommunityId == communityId && e.VenueId == x.VenueId)).OrderBy(x => x.Name).AsEnumerable().Select(x => Map(x, communityId)).ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminVenueResponse> CreateVenueAsync(string communityId, AdminVenueCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        ValidateVenue(request);
        if (request.Details is { } details &&
            (string.IsNullOrWhiteSpace(details.VenueType) || string.IsNullOrWhiteSpace(details.Address)))
            throw new DomainException("VENUE_DETAILS_REQUIRED");

        var venueId = $"ven_{Hash("venue.create", communityId, idempotencyKey)[..32]}";
        return await store.RunEventWriteAsync("event-write:" + venueId, null, async () =>
        {
            const string scope = "admin.venue.create";
            var requestHash = Hash(scope, communityId, JsonSerializer.Serialize(request, JsonOptions));
            var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == communityId && x.IdempotencyKey == idempotencyKey);
            if (replay is not null)
            {
                if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                return Map(store.Venues.SingleOrDefault(x => x.VenueId == replay.ResponseRef && x.CommunityId == communityId)
                    ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409));
            }

            var existing = store.Venues.SingleOrDefault(x => x.VenueId == venueId);
            if (existing is not null) return Map(existing);

            var row = new Venue
            {
                VenueId = venueId,
                CommunityId = communityId,
                Availability = request.Availability ?? "COMMUNITY",
                Name = request.Name.Trim(),
                CountryCode = request.CountryCode.ToUpperInvariant(),
                Region = request.Region?.Trim(),
                City = request.City?.Trim(),
                TimezoneId = request.TimezoneId
            };
            if (request.Details is not null) ApplyVenueDetails(row, request.Details);
            store.Add(row);
            store.Add(new IdempotencyRecord { Scope = scope, ActorId = communityId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = 201, ResponseRef = venueId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
            await store.SaveAsync(ct);
            return Map(row);
        }, ct);
    }

    public async Task<AdminVenueResponse> UpdateVenueAsync(string communityId, string venueId, AdminVenueUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        var venue = store.Venues.SingleOrDefault(x => x.CommunityId == communityId && x.VenueId == venueId)
            ?? throw new DomainException("VENUE_NOT_FOUND", 404);
        RequireVersion(ifMatch, venue.RowVersion);
        ValidateVenue(new(request.Name, request.CountryCode, request.TimezoneId, request.City, request.Region, request.Details, request.Availability));
        if (request.Details is { } details &&
            ((!string.IsNullOrWhiteSpace(venue.VenueType) && string.IsNullOrWhiteSpace(details.VenueType)) ||
             (!string.IsNullOrWhiteSpace(venue.Address) && string.IsNullOrWhiteSpace(details.Address))))
            throw new DomainException("VENUE_DETAILS_REQUIRED");
        if (request.Status is not ("ACTIVE" or "RETIRED")) throw new DomainException("VENUE_STATUS_INVALID");
        var now = DateTimeOffset.UtcNow;
        if (venue.TimezoneId != request.TimezoneId && store.Events.Any(x => x.VenueId == venueId && (x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.EndsAt > now))
            throw new DomainException("VENUE_TIMEZONE_IN_USE", 409);
        if (venue.Status != request.Status && request.Status == "RETIRED" && store.Events.Any(x => x.VenueId == venueId && (x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.EndsAt > now))
            throw new DomainException("VENUE_IN_USE", 409);
        venue.Name = request.Name.Trim();
        venue.CountryCode = request.CountryCode.ToUpperInvariant();
        venue.City = request.City?.Trim();
        venue.Region = request.Region?.Trim();
        venue.TimezoneId = request.TimezoneId;
        venue.Status = request.Status;
        if (request.Availability is not null) venue.Availability = request.Availability;
        if (request.Details is not null) ApplyVenueDetails(venue, request.Details);
        venue.UpdatedAt = now;
        await store.SaveAsync(ct);
        return Map(venue);
    }

    private static void ValidateVenue(AdminVenueCreateRequest request)
    {
        if (request.Availability is not null and not ("COMMUNITY" or "PLATFORM")) throw new DomainException("VENUE_AVAILABILITY_INVALID");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200) throw new DomainException("VENUE_INVALID");
        if (request.CountryCode is not { Length: 2 } || !request.CountryCode.All(char.IsAsciiLetter)) throw new DomainException("VENUE_COUNTRY_INVALID");
        if (request.City?.Length > 120 || request.Region?.Length > 120) throw new DomainException("VENUE_INVALID");
        if (string.IsNullOrWhiteSpace(request.TimezoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimezoneId, out _)) throw new DomainException("VENUE_TIMEZONE_INVALID");
        if (request.Details is not { } details) return;
        if (details.VenueType?.Length > 80 || details.Description?.Length > 500 ||
            details.VenueGroup?.Length > 120 || details.Locality?.Length > 120 ||
            details.Address?.Length > 300 || details.ContactPhone?.Length > 32 ||
            details.Cuisines is { Length: > 8 } || details.Cuisines?.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 80) == true)
            throw new DomainException("VENUE_DETAILS_INVALID");
        if (details.Latitude.HasValue != details.Longitude.HasValue ||
            (details.Latitude is double latitude && (!double.IsFinite(latitude) || Math.Abs(latitude) > 90)) ||
            (details.Longitude is double longitude && (!double.IsFinite(longitude) || Math.Abs(longitude) > 180)))
            throw new DomainException("VENUE_COORDINATES_INVALID");
    }

    private static void ApplyVenueDetails(Venue venue, AdminVenueDetails details)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        venue.VenueType = Clean(details.VenueType);
        venue.Cuisines = (details.Cuisines ?? []).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        venue.Description = Clean(details.Description);
        venue.VenueGroup = Clean(details.VenueGroup);
        venue.Locality = Clean(details.Locality);
        venue.Address = Clean(details.Address);
        venue.Latitude = details.Latitude;
        venue.Longitude = details.Longitude;
        venue.ContactPhone = Clean(details.ContactPhone);
    }

    internal static VenueDetails MapPublicVenueDetails(Venue venue) =>
        new(venue.VenueType, venue.Cuisines, venue.Description, venue.Locality, venue.Address, venue.Latitude, venue.Longitude);

    public Task<IReadOnlyList<VenuePackageResponse>> GetVenuePackagesAsync(string communityId, string? venueId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var venueIds = store.Venues.Where(x => x.CommunityId == communityId || x.Availability == "PLATFORM" || store.Events.Any(e => e.CommunityId == communityId && e.VenueId == x.VenueId)).Select(x => x.VenueId).ToArray();
        IReadOnlyList<VenuePackageResponse> result = store.VenuePackages
            .Where(x => venueIds.Contains(x.VenueId) && (venueId == null || x.VenueId == venueId))
            .OrderBy(x => x.Name).AsEnumerable().Select(MapVenuePackage).ToArray();
        return Task.FromResult(result);
    }

    public Task<VenuePackageResponse> GetVenuePackageAsync(string communityId, string venuePackageId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var package = FindVenuePackage(communityId, venuePackageId, false);
        return Task.FromResult(MapVenuePackage(package));
    }

    public async Task<VenuePackageResponse> CreateVenuePackageAsync(string communityId, AdminVenuePackageCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        ValidatePackage(communityId, request.VenueId, request.Name, request.Description, request.PriceMinor, request.Currency, request.MinGuests, request.MaxGuests);
        const string scope = "admin.venue_package.create";
        var hash = Hash(scope, communityId, JsonSerializer.Serialize(request, JsonOptions));
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == communityId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (replay.RequestHash != hash) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return MapVenuePackage(store.VenuePackages.Single(x => x.VenuePackageId == replay.ResponseRef));
        }
        var id = $"pkg_{Hash(scope, communityId, idempotencyKey)[..32]}";
        var row = new VenuePackage { VenuePackageId = id, VenueId = request.VenueId, Name = request.Name.Trim(), Description = request.Description?.Trim(), PriceMinor = request.PriceMinor, Currency = request.Currency.ToUpperInvariant(), MinGuests = request.MinGuests, MaxGuests = request.MaxGuests };
        store.Add(row);
        store.Add(new IdempotencyRecord { Scope = scope, ActorId = communityId, IdempotencyKey = idempotencyKey, RequestHash = hash, StatusCode = 201, ResponseRef = id, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
        await store.SaveAsync(ct);
        return MapVenuePackage(row);
    }

    public async Task<VenuePackageResponse> UpdateVenuePackageAsync(string communityId, string venuePackageId, AdminVenuePackageUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = FindVenuePackage(communityId, venuePackageId);
        RequireVersion(ifMatch, row.RowVersion);
        ValidatePackage(communityId, row.VenueId, request.Name, request.Description, request.PriceMinor, request.Currency, request.MinGuests, request.MaxGuests);
        if (request.Status is not ("ACTIVE" or "RETIRED")) throw new DomainException("VENUE_PACKAGE_STATUS_INVALID");
        row.Name = request.Name.Trim(); row.Description = request.Description?.Trim(); row.PriceMinor = request.PriceMinor; row.Currency = request.Currency.ToUpperInvariant(); row.MinGuests = request.MinGuests; row.MaxGuests = request.MaxGuests; row.Status = request.Status; row.UpdatedAt = DateTimeOffset.UtcNow;
        await store.SaveAsync(ct);
        return MapVenuePackage(row);
    }

    private VenuePackage FindVenuePackage(string communityId, string venuePackageId, bool ownerOnly = true) =>
        (from package in store.VenuePackages
         join venue in store.Venues on package.VenueId equals venue.VenueId
         where package.VenuePackageId == venuePackageId && (venue.CommunityId == communityId || (!ownerOnly && (venue.Availability == "PLATFORM" || store.Events.Any(e => e.CommunityId == communityId && e.VenueId == venue.VenueId))))
         select package).SingleOrDefault() ?? throw new DomainException("VENUE_PACKAGE_NOT_FOUND", 404);

    private void Validate(string communityId, string name, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, string? venueId, short? capacity, short? minAttendees, string? theme, string? venuePackageId, string? customVenueText, bool keepPackage = false, bool keepVenue = false)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 250 || description?.Length > 2000 || theme?.Length > 120 || customVenueText?.Length > 300) throw new DomainException("EVENT_INVALID");
        if (endsAt <= startsAt) throw new DomainException("EVENT_TIME_RANGE_INVALID");
        if (capacity is <= 0 || minAttendees is <= 0 || (minAttendees is not null && (capacity is null || minAttendees > capacity))) throw new DomainException("EVENT_GUEST_LIMITS_INVALID");
        if (venueId is not null && !store.Venues.Any(x => x.VenueId == venueId && (keepVenue || x.CommunityId == communityId || x.Availability == "PLATFORM") && x.Status == "ACTIVE")) throw new DomainException("VENUE_NOT_FOUND", 404);
        if (venuePackageId is not null && !keepPackage)
        {
            var package = store.VenuePackages.SingleOrDefault(x => x.VenuePackageId == venuePackageId && x.VenueId == venueId && x.Status == "ACTIVE")
                ?? throw new DomainException("VENUE_PACKAGE_NOT_FOUND", 404);
            if (capacity is null || capacity < package.MinGuests || capacity > package.MaxGuests) throw new DomainException("EVENT_GUEST_LIMITS_INVALID");
        }
    }

    private void ValidatePackage(string communityId, string venueId, string name, string? description, int priceMinor, string currency, short minGuests, short maxGuests)
    {
        if (!store.Venues.Any(x => x.VenueId == venueId && x.CommunityId == communityId && x.Status == "ACTIVE")) throw new DomainException("VENUE_NOT_FOUND", 404);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || description?.Length > 500 || priceMinor < 0 || currency.Length != 3 || !currency.All(char.IsAsciiLetter) || minGuests <= 0 || maxGuests < minGuests) throw new DomainException("VENUE_PACKAGE_INVALID");
    }

    private EventRecord FindEvent(string communityId, string id) => store.Events.SingleOrDefault(x => x.EventId == id && x.CommunityId == communityId) ?? throw new DomainException("EVENT_NOT_FOUND", 404);

    // Events are community-wide, so the change has no member scope and reaches every device's sync feed.
    private void AddChange(EventRecord x)
    {
        if (x.Status == "DRAFT") return;
        store.Add(new SyncChange
        {
            CommunityId = x.CommunityId,
            ResourceType = "EVENT",
            ResourceId = x.EventId,
            ChangeType = "UPSERT",
            PayloadJson = JsonSerializer.Serialize(new { event_id = x.EventId, x.Name, x.StartsAt, x.EndsAt, x.Status, x.LiveModeEnabled, x.VenueId, x.HostMemberId, x.Origin, x.Capacity, x.MinAttendees, x.Theme, x.VenuePackageId, x.CustomVenueText, check_in_required = ActivePolicy(x.EventId)?.CheckInRequired ?? false }, JsonOptions)
        });
    }

    private void QueueAttendeeNotifications(EventRecord row, string eventType)
    {
        var recipients = store.Registrations
            .Where(x => x.EventId == row.EventId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"))
            .Select(x => x.MemberId).Distinct().ToArray();
        foreach (var memberId in recipients)
        {
            store.Add(new OutboxEvent
            {
                AggregateType = "EVENT",
                AggregateId = row.EventId,
                EventType = eventType,
                PayloadJson = JsonSerializer.Serialize(new { event_id = row.EventId, member_id = memberId }, JsonOptions)
            });
        }
    }

    private IReadOnlyList<AdminEventResponse> MapAll(IReadOnlyList<EventRecord> events)
    {
        var eventIds = events.Select(x => x.EventId).ToArray();
        var now = DateTimeOffset.UtcNow;
        var liveCounts = store.LiveSessions
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ACTIVE" && x.ActiveUntil > now)
            .Select(x => x.EventId).ToList()
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var attendeeCounts = store.Registrations
            .Where(x => eventIds.Contains(x.EventId) && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"))
            .Select(x => x.EventId).ToList()
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var venueIds = events.Where(x => x.VenueId != null).Select(x => x.VenueId!).Distinct().ToArray();
        var venueNames = store.Venues.Where(x => venueIds.Contains(x.VenueId)).ToDictionary(x => x.VenueId, x => x.Name);
        var packageIds = events.Where(x => x.VenuePackageId != null).Select(x => x.VenuePackageId!).Distinct().ToArray();
        var packageNames = store.VenuePackages.Where(x => packageIds.Contains(x.VenuePackageId)).ToDictionary(x => x.VenuePackageId, x => x.Name);
        var policies = store.MatchingPolicies
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ACTIVE")
            .OrderByDescending(x => x.PolicyVersion)
            .ToList()
            .GroupBy(x => x.EventId)
            .ToDictionary(x => x.Key, x => x.First());

        return events.Select(x => new AdminEventResponse(
            x.EventId, x.CommunityId, x.Name, x.Description, x.StartsAt, x.EndsAt, x.Status, x.LiveModeEnabled,
            policies.GetValueOrDefault(x.EventId)?.CheckInRequired ?? false,
            x.VenueId, x.VenueId is not null ? venueNames.GetValueOrDefault(x.VenueId) : null,
            attendeeCounts.GetValueOrDefault(x.EventId, 0), liveCounts.GetValueOrDefault(x.EventId, 0),
            x.CreatedAt, x.UpdatedAt, $"\"{x.RowVersion}\"", x.HostMemberId, x.Origin, x.Capacity, x.MinAttendees, x.Theme,
            x.VenuePackageId, x.VenuePackageId is null ? null : packageNames.GetValueOrDefault(x.VenuePackageId), x.CustomVenueText, x.CancellationReason)).ToArray();
    }

    private EventMatchingPolicy? ActivePolicy(string eventId) => store.MatchingPolicies
        .Where(x => x.EventId == eventId && x.Status == "ACTIVE")
        .OrderByDescending(x => x.PolicyVersion)
        .FirstOrDefault();

    private static AdminVenueResponse Map(Venue x, string? communityId = null) => new(x.VenueId, x.Name, x.CountryCode, x.Region, x.City, x.TimezoneId, x.Status, x.CreatedAt, $"\"{x.RowVersion}\"",
        new(x.VenueType, x.Cuisines, x.Description, x.VenueGroup, x.Locality, x.Address, x.Latitude, x.Longitude, x.ContactPhone), x.Availability, x.CommunityId, communityId is null || x.CommunityId == communityId || x.Availability == "PLATFORM");
    internal static VenuePackageResponse MapVenuePackage(VenuePackage x) => new(x.VenuePackageId, x.VenueId, x.Name, x.Description, x.PriceMinor, x.Currency, x.MinGuests, x.MaxGuests, x.Status, $"\"{x.RowVersion}\"");
    private static string AggregateKey(string eventId, string memberId)
    {
        var value = $"{eventId}:{memberId}";
        return value.Length <= 64 ? value : $"agg_{Hash(eventId, memberId)[..60]}";
    }
    private static string Hash(params string?[] values) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', values)))).ToLowerInvariant();
    private static void RequireVersion(string? ifMatch, long version)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (!string.Equals(ifMatch, $"\"{version}\"", StringComparison.Ordinal)) throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
    }
}
