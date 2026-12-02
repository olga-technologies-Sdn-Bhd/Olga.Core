using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminEventService
{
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
    Task<RegistrationResponse> CheckInAsync(string eventId, string memberId, CancellationToken ct);
    // What the venue QR code holds, for members to check themselves in.
    Task<AdminEventCheckInQrResponse> GetCheckInQrAsync(string eventId, CancellationToken ct);
    // Partner report: registrations, check-ins, no-shows, Commits, connections and NLP matches.
    Task<AdminEventReportResponse> GetReportAsync(string eventId, CancellationToken ct);
    // Who is live now, soonest to expire first.
    Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string communityId, string eventId, CancellationToken ct);
    // Same effect as the member stopping Live Mode.
    Task EndLiveSessionAsync(string communityId, string eventId, string memberId, CancellationToken ct);
    Task<IReadOnlyList<AdminVenueResponse>> GetVenuesAsync(string communityId, CancellationToken ct);
    Task<AdminVenueResponse> CreateVenueAsync(string communityId, AdminVenueCreateRequest request, string idempotencyKey, CancellationToken ct);
}

public sealed class AdminEventService(ICoreStore store, IIdentityProtector? identityProtector = null) : IAdminEventService
{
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
    public Task<IReadOnlyList<AdminLiveSessionResponse>> GetLiveSessionsAsync(string eventId, CancellationToken ct) => GetLiveSessionsAsync("olga", eventId, ct);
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

    public Task<AdminEventResponse> GetEventAsync(string communityId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(MapAll([FindEvent(communityId, eventId)])[0]);
    }

    public async Task<AdminEventResponse> CreateEventAsync(string communityId, AdminEventCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        Validate(communityId, request.Name, request.Description, request.StartsAt, request.EndsAt, request.VenueId);
        const string scope = "admin.event.create";
        var requestHash = Hash(scope, communityId, JsonSerializer.Serialize(request, JsonOptions));
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == communityId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return MapAll([store.Events.SingleOrDefault(x => x.EventId == replay.ResponseRef && x.CommunityId == communityId)
                ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409)])[0];
        }
        // Event ID is derived from the idempotency key so a retried create returns the original event.
        var eventId = $"evt_{Hash("event.create", communityId, idempotencyKey)[..32]}";
        var existing = store.Events.SingleOrDefault(x => x.EventId == eventId);
        if (existing is not null) return MapAll([existing])[0];

        var row = new EventRecord
        {
            EventId = eventId,
            CommunityId = communityId,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            StartsAt = request.StartsAt,
            EndsAt = request.EndsAt,
            VenueId = request.VenueId,
            LiveModeEnabled = request.LiveModeEnabled,
            Status = request.Publish ? "PUBLISHED" : "DRAFT"
        };
        store.Add(row);
        store.Add(new IdempotencyRecord { Scope = scope, ActorId = communityId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = 201, ResponseRef = eventId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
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
        Validate(communityId, request.Name, request.Description, request.StartsAt, request.EndsAt, request.VenueId);
        row.Name = request.Name.Trim();
        row.Description = request.Description?.Trim();
        row.StartsAt = request.StartsAt;
        row.EndsAt = request.EndsAt;
        row.VenueId = request.VenueId;
        row.LiveModeEnabled = request.LiveModeEnabled;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        AddChange(row);
        await store.SaveAsync(ct);
        return MapAll([row])[0];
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

    public async Task<AdminEventResponse> CancelEventAsync(string communityId, string eventId, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status == "CANCELLED") return MapAll([row])[0];
        if (row.Status == "COMPLETED") throw new DomainException("EVENT_STATE_CONFLICT", 409);
        var now = DateTimeOffset.UtcNow;
        row.Status = "CANCELLED";
        row.UpdatedAt = now;
        // Nobody can stay live at a cancelled event.
        foreach (var session in store.LiveSessions.Where(x => x.EventId == eventId && x.Status == "ACTIVE").ToArray())
        {
            session.Status = "DISABLED";
            session.RevokedAt = now;
            session.UpdatedAt = now;
        }
        AddChange(row);
        await store.SaveAsync(ct);
        return MapAll([row])[0];
    }

    public async Task<AdminEventResponse> UpdateMatchingPolicyAsync(string communityId, string eventId, AdminEventMatchingPolicyUpdateRequest request, CancellationToken ct)
    {
        var row = FindEvent(communityId, eventId);
        if (row.Status is not ("PUBLISHED" or "ACTIVE")) throw new DomainException("EVENT_STATE_CONFLICT", 409);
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
        _ = FindEvent(communityId, eventId);
        var evt = FindEvent(eventId);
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
        store.Add(new AuditEvent
        {
            ActorId = actorId,
            CommunityId = evt.CommunityId,
            Action = "EVENT_ATTENDEE_CHECKED_IN",
            ResourceType = "EVENT",
            ResourceId = eventId,
            CorrelationId = correlationId,
            OccurredAt = now
        });
        await store.SaveAsync(ct);
        return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
    }

    public Task<AdminEventCheckInQrResponse> GetCheckInQrAsync(string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = FindEvent(eventId);
        var protector = identityProtector ?? throw new InvalidOperationException("Check-in QR codes need the identity protector.");
        var token = protector.EventCheckInToken(evt.EventId);
        return Task.FromResult(new AdminEventCheckInQrResponse(evt.EventId, token, EventCheckIn.QrPayload(evt.EventId, token), EventCheckIn.OpensAt(evt), evt.EndsAt));
    }

    public async Task<AdminEventReportResponse> GetReportAsync(string eventId, CancellationToken ct)
    {
        var evt = FindEvent(eventId);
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

    public async Task EndLiveSessionAsync(string communityId, string eventId, string memberId, CancellationToken ct)
    {
        var evt = FindEvent(communityId, eventId);
        var now = DateTimeOffset.UtcNow;
        var session = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE" && x.ActiveUntil > now)
            ?? throw new DomainException("LIVE_MODE_NOT_ACTIVE", 404);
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

    public Task<IReadOnlyList<AdminVenueResponse>> GetVenuesAsync(string communityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<AdminVenueResponse> result = store.Venues.Where(x => x.CommunityId == communityId).OrderBy(x => x.Name).AsEnumerable().Select(Map).ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminVenueResponse> CreateVenueAsync(string communityId, AdminVenueCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200) throw new DomainException("VENUE_INVALID");
        if (request.CountryCode is not { Length: 2 } || !request.CountryCode.All(char.IsAsciiLetter)) throw new DomainException("VENUE_COUNTRY_INVALID");
        if (request.City?.Length > 120 || request.Region?.Length > 120) throw new DomainException("VENUE_INVALID");
        if (string.IsNullOrWhiteSpace(request.TimezoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimezoneId, out _)) throw new DomainException("VENUE_TIMEZONE_INVALID");

        const string scope = "admin.venue.create";
        var requestHash = Hash(scope, communityId, JsonSerializer.Serialize(request, JsonOptions));
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == communityId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return Map(store.Venues.SingleOrDefault(x => x.VenueId == replay.ResponseRef && x.CommunityId == communityId)
                ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409));
        }

        var venueId = $"ven_{Hash("venue.create", communityId, idempotencyKey)[..32]}";
        var existing = store.Venues.SingleOrDefault(x => x.VenueId == venueId);
        if (existing is not null) return Map(existing);

        var row = new Venue
        {
            VenueId = venueId,
            CommunityId = communityId,
            Name = request.Name.Trim(),
            CountryCode = request.CountryCode.ToUpperInvariant(),
            Region = request.Region?.Trim(),
            City = request.City?.Trim(),
            TimezoneId = request.TimezoneId
        };
        store.Add(row);
        store.Add(new IdempotencyRecord { Scope = scope, ActorId = communityId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = 201, ResponseRef = venueId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) });
        await store.SaveAsync(ct);
        return Map(row);
    }

    private void Validate(string communityId, string name, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, string? venueId)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 250 || description?.Length > 2000) throw new DomainException("EVENT_INVALID");
        if (endsAt <= startsAt) throw new DomainException("EVENT_TIME_RANGE_INVALID");
        if (venueId is not null && !store.Venues.Any(x => x.VenueId == venueId && x.CommunityId == communityId && x.Status == "ACTIVE")) throw new DomainException("VENUE_NOT_FOUND", 404);
    }

    private EventRecord FindEvent(string communityId, string id) => store.Events.SingleOrDefault(x => x.EventId == id && x.CommunityId == communityId) ?? throw new DomainException("EVENT_NOT_FOUND", 404);

    // Events are community-wide, so the change has no member scope and reaches every device's sync feed.
    private void AddChange(EventRecord x) => store.Add(new SyncChange
    {
        CommunityId = x.CommunityId,
        ResourceType = "EVENT",
        ResourceId = x.EventId,
        ChangeType = "UPSERT",
        PayloadJson = JsonSerializer.Serialize(new { event_id = x.EventId, x.Name, x.StartsAt, x.EndsAt, x.Status, x.LiveModeEnabled, x.VenueId, check_in_required = ActivePolicy(x.EventId)?.CheckInRequired ?? false }, JsonOptions)
    });

    private IReadOnlyList<AdminEventResponse> MapAll(IReadOnlyList<EventRecord> events)
    {
        var eventIds = events.Select(x => x.EventId).ToArray();
        var now = DateTimeOffset.UtcNow;
        var liveCounts = store.LiveSessions
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ACTIVE" && x.ActiveUntil > now)
            .Select(x => x.EventId).ToList()
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var attendeeCounts = store.Registrations
            .Where(x => eventIds.Contains(x.EventId) && x.Status != "CANCELLED")
            .Select(x => x.EventId).ToList()
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var venueIds = events.Where(x => x.VenueId != null).Select(x => x.VenueId!).Distinct().ToArray();
        var venueNames = store.Venues.Where(x => venueIds.Contains(x.VenueId)).ToDictionary(x => x.VenueId, x => x.Name);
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
            x.CreatedAt, x.UpdatedAt, $"\"{x.RowVersion}\"")).ToArray();
    }

    private EventMatchingPolicy? ActivePolicy(string eventId) => store.MatchingPolicies
        .Where(x => x.EventId == eventId && x.Status == "ACTIVE")
        .OrderByDescending(x => x.PolicyVersion)
        .FirstOrDefault();

    private static AdminVenueResponse Map(Venue x) => new(x.VenueId, x.Name, x.CountryCode, x.Region, x.City, x.TimezoneId, x.Status, x.CreatedAt, $"\"{x.RowVersion}\"");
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
