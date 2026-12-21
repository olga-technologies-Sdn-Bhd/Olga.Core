using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IHostedEventService
{
    Task<IReadOnlyList<HostedEventResponse>> ListAsync(string memberId, CancellationToken ct);
    Task<HostedEventResponse> GetAsync(string memberId, string eventId, CancellationToken ct);
    Task<HostedEventInvitationResponse> GetInvitationAsync(string memberId, string eventId, CancellationToken ct);
    Task<IReadOnlyList<HostedVenueOption>> GetVenueOptionsAsync(string memberId, CancellationToken ct);
    VenueOverlapResponse CheckVenueOverlap(string memberId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId);
    Task<HostedEventResponse> CreateAsync(string memberId, HostedEventCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<HostedEventResponse> UpdateAsync(string memberId, string eventId, HostedEventUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<HostedEventResponse> PublishAsync(string memberId, string eventId, string? ifMatch, CancellationToken ct);
    Task<HostedEventResponse> CancelAsync(string memberId, string eventId, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<HostedEventInvitationResponse>> InviteAsync(string memberId, string eventId, HostedEventInvitationRequest request, string? ifMatch, CancellationToken ct);
    Task<HostedEventInvitationResponse> DecideInvitationAsync(string memberId, string eventId, bool accept, string? ifMatch, CancellationToken ct);
    Task<HostedEventDashboardResponse> DashboardAsync(string memberId, string eventId, CancellationToken ct);
}

public sealed class HostedEventService(ICoreStore store, IEventAuthoringService events) : IHostedEventService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<HostedEventResponse>> ListAsync(string memberId, CancellationToken ct)
    {
        return (await events.GetHostedEventsAsync(ActiveCommunity(memberId), memberId, ct)).Select(MapEvent).ToArray();
    }

    public VenueOverlapResponse CheckVenueOverlap(string memberId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId)
    {
        var communityId = ActiveCommunity(memberId);
        if (eventId is not null) RequireOwned(memberId, eventId);
        return AdminEventService.CheckVenueOverlap(store, communityId, venueId, startsAt, endsAt, eventId);
    }

    public Task<IReadOnlyList<HostedVenueOption>> GetVenueOptionsAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var communityId = ActiveCommunity(memberId);
        var venues = store.Venues.Where(x => (x.CommunityId == communityId || x.Availability == "PLATFORM") && x.Status == "ACTIVE").OrderBy(x => x.Name).ToArray();
        var ids = venues.Select(x => x.VenueId).ToArray();
        var packages = store.VenuePackages.Where(x => ids.Contains(x.VenueId) && x.Status == "ACTIVE").OrderBy(x => x.Name)
            .AsEnumerable().ToLookup(x => x.VenueId, AdminEventService.MapVenuePackage);
        return Task.FromResult<IReadOnlyList<HostedVenueOption>>(venues
            .Select(x => new HostedVenueOption(x.VenueId, x.Name, x.City, x.TimezoneId, packages[x.VenueId].ToArray(), AdminEventService.MapPublicVenueDetails(x))).ToArray());
    }

    public async Task<HostedEventResponse> GetAsync(string memberId, string eventId, CancellationToken ct)
    {
        var row = RequireOwned(memberId, eventId);
        return MapEvent(await events.GetEventAsync(row.CommunityId, eventId, ct));
    }

    public Task<HostedEventInvitationResponse> GetInvitationAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var row = (from invitation in store.Registrations
                   join evt in store.Events on invitation.EventId equals evt.EventId
                   join member in store.Accounts on invitation.MemberId equals member.MemberId
                   where invitation.EventId == eventId && invitation.MemberId == memberId && invitation.Source == "HOST_INVITE"
                       && member.CommunityId == evt.CommunityId && member.Status == "ACTIVE" && member.DeletedAt == null
                   select invitation).SingleOrDefault() ?? throw new DomainException("EVENT_INVITATION_NOT_FOUND", 404);
        return Task.FromResult(MapInvitation(row));
    }

    public async Task<HostedEventResponse> CreateAsync(string memberId, HostedEventCreateRequest request, string idempotencyKey, CancellationToken ct) =>
        MapEvent(await events.CreateMemberEventAsync(memberId, new AdminEventCreateRequest(request.Name, request.StartsAt, request.EndsAt, request.Description, request.VenueId,
            LiveModeEnabled: true, Publish: false, HostMemberId: memberId, Capacity: request.Capacity, MinAttendees: request.MinAttendees,
            Theme: request.Theme, VenuePackageId: request.VenuePackageId, CustomVenueText: request.CustomVenueText), idempotencyKey, ct));

    public async Task<HostedEventResponse> UpdateAsync(string memberId, string eventId, HostedEventUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = RequireOwned(memberId, eventId);
        return MapEvent(await events.UpdateEventAsync(row.CommunityId, eventId, new AdminEventUpdateRequest(request.Name, request.StartsAt, request.EndsAt,
            request.Description, request.VenueId, row.LiveModeEnabled, request.Capacity, request.MinAttendees, request.Theme, request.VenuePackageId, request.CustomVenueText), ifMatch, ct));
    }

    public async Task<HostedEventResponse> PublishAsync(string memberId, string eventId, string? ifMatch, CancellationToken ct)
    {
        var row = RequireOwned(memberId, eventId);
        return MapEvent(await events.PublishEventAsync(row.CommunityId, eventId, ifMatch, ct));
    }

    public async Task<HostedEventResponse> CancelAsync(string memberId, string eventId, string? ifMatch, CancellationToken ct)
    {
        var row = RequireOwned(memberId, eventId);
        return MapEvent(await events.CancelEventAsync(row.CommunityId, eventId, ifMatch, ct));
    }

    public async Task<IReadOnlyList<HostedEventInvitationResponse>> InviteAsync(string memberId, string eventId, HostedEventInvitationRequest request, string? ifMatch, CancellationToken ct)
    {
        var evt = RequireOwned(memberId, eventId);
        if (evt.Status is not ("PUBLISHED" or "ACTIVE") || evt.EndsAt <= DateTimeOffset.UtcNow)
            throw new DomainException("EVENT_NOT_AVAILABLE", 409);
        var targets = request.MemberIds?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (targets.Length is 0 or > 100 || targets.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 64 || x == memberId)) throw new DomainException("EVENT_INVITE_INVALID");
        if (store.Accounts.Count(x => targets.Contains(x.MemberId) && x.CommunityId == evt.CommunityId && x.Status == "ACTIVE" && x.DeletedAt == null) != targets.Length) throw new DomainException("EVENT_INVITEE_NOT_FOUND", 404);
        RequireVersion(ifMatch, evt.RowVersion);
        var existing = store.Registrations.Where(x => x.EventId == eventId && targets.Contains(x.MemberId)).ToDictionary(x => x.MemberId);
        foreach (var target in targets.Where(x => !existing.ContainsKey(x)))
        {
            var invitation = new EventRegistration { EventId = eventId, MemberId = target, InvitedByMemberId = memberId, Status = "INVITED", Source = "HOST_INVITE" };
            store.Add(invitation);
            AddRegistrationChange(evt.CommunityId, invitation, invitation.RowVersion);
        }
        await store.SaveAsync(ct);
        return MapInvitations(store.Registrations.Where(x => x.EventId == eventId && targets.Contains(x.MemberId)).ToArray());
    }

    public async Task<HostedEventInvitationResponse> DecideInvitationAsync(string memberId, string eventId, bool accept, string? ifMatch, CancellationToken ct)
    {
        var row = store.Registrations.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId) ?? throw new DomainException("EVENT_INVITATION_NOT_FOUND", 404);
        if (row.Status != "INVITED") throw new DomainException("EVENT_INVITATION_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        var evt = store.Events.Single(x => x.EventId == eventId);
        if (evt.Status is not ("PUBLISHED" or "ACTIVE") || evt.EndsAt <= DateTimeOffset.UtcNow)
            throw new DomainException("EVENT_NOT_AVAILABLE", 409);
        if (!store.Accounts.Any(x => x.MemberId == memberId && x.CommunityId == evt.CommunityId && x.Status == "ACTIVE" && x.DeletedAt == null))
            throw new DomainException("EVENT_INVITATION_NOT_FOUND", 404);
        if (accept)
        {
            var confirmed = store.Registrations.Count(x => x.EventId == eventId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"));
            if (evt.Capacity is { } capacity && confirmed >= capacity) throw new DomainException("EVENT_CAPACITY_EXCEEDED", 409);
            row.Status = "REGISTERED";
            row.RegisteredAt = DateTimeOffset.UtcNow;
        }
        else row.Status = "DECLINED";
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await store.SaveAsync(ct);
        AddRegistrationChange(evt.CommunityId, row, row.RowVersion);
        await store.SaveAsync(ct);
        return MapInvitation(row);
    }

    public Task<HostedEventDashboardResponse> DashboardAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = RequireOwned(memberId, eventId);
        var rows = store.Registrations.Where(x => x.EventId == eventId).ToArray();
        var confirmed = rows.Count(x => x.Status is "REGISTERED" or "CHECKED_IN");
        return Task.FromResult(new HostedEventDashboardResponse(eventId, rows.Count(x => x.Status == "INVITED"), confirmed,
            rows.Count(x => x.Status == "DECLINED"), rows.Count(x => x.Status == "CANCELLED"), evt.Capacity, evt.MinAttendees,
            evt.MinAttendees is null || confirmed >= evt.MinAttendees, MapInvitations(rows)));
    }

    private EventRecord RequireOwned(string memberId, string eventId) =>
        (from evt in store.Events
         join host in store.Accounts on evt.HostMemberId equals host.MemberId
         where evt.EventId == eventId && evt.HostMemberId == memberId && evt.Origin == "MEMBER"
             && host.CommunityId == evt.CommunityId && host.Status == "ACTIVE" && host.DeletedAt == null
         select evt).SingleOrDefault() ?? throw new DomainException("HOSTED_EVENT_NOT_FOUND", 404);
    private string ActiveCommunity(string memberId) => store.Accounts.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.DeletedAt == null)
        .Select(x => x.CommunityId).SingleOrDefault() ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
    private static HostedEventResponse MapEvent(AdminEventResponse value) => new(value.EventId, value.CommunityId,
        value.Name, value.Description, value.StartsAt, value.EndsAt, value.Status, value.LiveModeEnabled, value.CheckInRequired,
        value.VenueId, value.Venue, value.AttendeeCount, value.LiveCount, value.CreatedAt, value.UpdatedAt, value.ETag,
        value.HostMemberId, value.Origin, value.Capacity, value.MinAttendees, value.Theme, value.VenuePackageId, value.VenuePackage, value.CustomVenueText);

    private static IReadOnlyList<HostedEventInvitationResponse> MapInvitations(IEnumerable<EventRegistration> rows) => rows.OrderBy(x => x.MemberId).Select(MapInvitation).ToArray();
    private static HostedEventInvitationResponse MapInvitation(EventRegistration x) => new(x.EventId, x.MemberId, x.Status, $"\"{x.RowVersion}\"");
    private void AddRegistrationChange(string communityId, EventRegistration registration, long resourceVersion)
    {
        var payload = JsonSerializer.Serialize(new { event_id = registration.EventId, member_id = registration.MemberId, status = registration.Status, etag = $"\"{resourceVersion}\"" }, JsonOptions);
        store.Add(new SyncChange { CommunityId = communityId, MemberScopeId = registration.MemberId, ResourceType = "EVENT_REGISTRATION", ResourceId = registration.EventId, ChangeType = "UPSERT", ResourceVersion = resourceVersion, PayloadJson = payload });
        store.Add(new OutboxEvent { AggregateType = "EVENT_REGISTRATION", AggregateId = AggregateKey(registration.EventId, registration.MemberId), EventType = "EventRegistrationChanged.v1", PayloadJson = payload });
        if (registration.Status == "INVITED")
            store.Add(new OutboxEvent { AggregateType = "EVENT", AggregateId = registration.EventId, EventType = "HostedEventInvited.v1", PayloadJson = payload });
    }
    private static string AggregateKey(string eventId, string memberId)
    {
        var value = $"{eventId}:{memberId}";
        return value.Length <= 64 ? value : $"agg_{Hash(eventId, memberId)[..60]}";
    }
    private static string Hash(params string[] values) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', values)))).ToLowerInvariant();
    private static void RequireVersion(string? ifMatch, long version)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (ifMatch != $"\"{version}\"") throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
    }
}
