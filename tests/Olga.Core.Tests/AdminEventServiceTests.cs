using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class AdminEventServiceTests
{
    [Fact]
    public async Task Lifecycle_pages_filter_by_schedule_and_keep_upcoming_cursor_order()
    {
        await using var db = Db();
        var now = DateTimeOffset.UtcNow;
        db.EventRecords.AddRange(
            new EventRecord { EventId = "soon", Name = "Soon", StartsAt = now.AddDays(1), EndsAt = now.AddDays(2) },
            new EventRecord { EventId = "later", Name = "Later", StartsAt = now.AddDays(3), EndsAt = now.AddDays(4) },
            new EventRecord { EventId = "live", Name = "Live", StartsAt = now.AddHours(-1), EndsAt = now.AddHours(1) },
            new EventRecord { EventId = "ended", Name = "Ended", StartsAt = now.AddDays(-2), EndsAt = now.AddDays(-1) },
            new EventRecord { EventId = "cancelled", Name = "Cancelled", Status = "CANCELLED", StartsAt = now.AddDays(1), EndsAt = now.AddDays(2) });
        await db.SaveChangesAsync();
        var admin = new AdminEventService(db);

        var first = await admin.PageEventsAsync("olga", "UPCOMING", null, null, 1, default);
        Assert.Equal("soon", Assert.Single(first.Items).EventId);
        Assert.NotNull(first.NextCursor);
        var second = await admin.PageEventsAsync("olga", "UPCOMING", null, first.NextCursor, 1, default);
        Assert.Equal("later", Assert.Single(second.Items).EventId);
        Assert.Null(second.NextCursor);
        Assert.Equal("live", Assert.Single((await admin.PageEventsAsync("olga", "LIVE", null, null, null, default)).Items).EventId);
        Assert.Equal("ended", Assert.Single((await admin.PageEventsAsync("olga", "COMPLETED", null, null, null, default)).Items).EventId);
        Assert.Equal("cancelled", Assert.Single((await admin.PageEventsAsync("olga", "CANCELLED", null, null, null, default)).Items).EventId);
    }

    [Fact]
    public async Task Admin_cancellation_requires_a_reason_and_queues_notices_for_confirmed_attendees()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var evt = await admin.CreateEventAsync("olga",
            new("Summit", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2), Publish: true), "create-notices", default);
        db.Set<EventRegistration>().AddRange(
            new EventRegistration { EventId = evt.EventId, MemberId = "registered", Status = "REGISTERED" },
            new EventRegistration { EventId = evt.EventId, MemberId = "checked_in", Status = "CHECKED_IN" },
            new EventRegistration { EventId = evt.EventId, MemberId = "invited", Status = "INVITED" });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            admin.CancelEventWithReasonAsync("olga", evt.EventId, "  ", evt.ETag, default));
        Assert.Equal("EVENT_CANCELLATION_REASON_INVALID", error.Code);
        Assert.Empty(db.OutboxEvents.Where(x => x.EventType == "EventCancelled.v1"));

        var cancelled = await admin.CancelEventWithReasonAsync("olga", evt.EventId, " Venue unavailable. ", evt.ETag, default);
        Assert.Equal("Venue unavailable.", cancelled.CancellationReason);
        Assert.Equal("CANCELLED", cancelled.Status);
        Assert.Equal(2, db.OutboxEvents.Count(x => x.EventType == "EventCancelled.v1"));
    }

    [Fact]
    public async Task Created_draft_is_hidden_until_published_and_create_is_idempotent()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var request = new AdminEventCreateRequest("Summit", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2));

        var created = await admin.CreateEventAsync("olga", request, "create-1", default);
        var replay = await admin.CreateEventAsync("olga", request, "create-1", default);
        Assert.Equal(created.EventId, replay.EventId);
        Assert.Equal("DRAFT", created.Status);
        Assert.Empty(await Core(db).GetEventsAsync(null, default));

        await admin.PublishEventAsync(created.EventId, default);
        Assert.Single(await Core(db).GetEventsAsync(null, default));
        Assert.Contains(db.Changes, x => x.ResourceType == "EVENT" && x.MemberScopeId == null);
    }

    [Fact]
    public async Task Invalid_time_range_and_unknown_venue_are_rejected()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var now = DateTimeOffset.UtcNow;

        var range = await Assert.ThrowsAsync<DomainException>(() => admin.CreateEventAsync("olga", new("X", now.AddDays(2), now.AddDays(1)), "k1", default));
        var venue = await Assert.ThrowsAsync<DomainException>(() => admin.CreateEventAsync("olga", new("X", now, now.AddDays(1), VenueId: "missing"), "k2", default));

        Assert.Equal("EVENT_TIME_RANGE_INVALID", range.Code);
        Assert.Equal("VENUE_NOT_FOUND", venue.Code);
    }

    [Fact]
    public async Task Cancel_disables_active_live_sessions_and_blocks_further_edits()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var venue = await admin.CreateVenueAsync(new("Hall", "in", "UTC", "Pune"), "venue-1", default);
        var evt = await admin.CreateEventAsync("olga", new("Expo", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), VenueId: venue.VenueId, Publish: true), "create-2", default);
        db.LiveModeSessions.Add(new LiveModeSession { EventId = evt.EventId, MemberId = "A", Status = "ACTIVE", ActiveUntil = DateTimeOffset.UtcNow.AddHours(1) });
        await db.SaveChangesAsync();

        var cancelled = await admin.CancelEventAsync(evt.EventId, default);

        Assert.Equal("CANCELLED", cancelled.Status);
        Assert.Equal("Hall", cancelled.Venue);
        Assert.Equal("DISABLED", db.LiveModeSessions.Single().Status);
        var edit = await Assert.ThrowsAsync<DomainException>(() => admin.UpdateEventAsync(evt.EventId, new("Expo 2", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1)), default));
        Assert.Equal("EVENT_NOT_EDITABLE", edit.Code);
    }

    [Fact]
    public async Task Attendees_list_registrations_with_profile_and_live_state()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var evt = await admin.CreateEventAsync("olga", new("Meetup", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), Publish: true), "create-3", default);
        db.MemberProfiles.Add(new MemberProfile { MemberId = "A", DisplayName = "Asha", Headline = "Engineer" });
        db.EventRegistrations.AddRange(new EventRegistration { EventId = evt.EventId, MemberId = "A" }, new EventRegistration { EventId = evt.EventId, MemberId = "B" });
        db.LiveModeSessions.Add(new LiveModeSession { EventId = evt.EventId, MemberId = "A", ActiveUntil = DateTimeOffset.UtcNow.AddHours(1) });
        await db.SaveChangesAsync();

        var attendees = await admin.GetAttendeesAsync(evt.EventId, default);
        var missing = await Assert.ThrowsAsync<DomainException>(() => admin.GetAttendeesAsync("missing", default));

        var asha = attendees.Single(x => x.MemberId == "A");
        var unknown = attendees.Single(x => x.MemberId == "B");
        Assert.Equal(("Asha", "Engineer", true), (asha.DisplayName, asha.Headline, asha.IsLive));
        Assert.Equal(("B", false), (unknown.DisplayName, unknown.IsLive));
        Assert.Equal(404, missing.StatusCode);
    }

    [Fact]
    public async Task Venue_create_is_idempotent_and_validates_country_and_timezone()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);

        var request = new AdminVenueCreateRequest(" Hall ", "my", "UTC");
        var created = await admin.CreateVenueAsync(request, "venue-2", default);
        var replay = await admin.CreateVenueAsync(request, "venue-2", default);
        var conflict = await Assert.ThrowsAsync<DomainException>(() => admin.CreateVenueAsync(
            new("Other", "in", "UTC"), "venue-2", default));
        var country = await Assert.ThrowsAsync<DomainException>(() => admin.CreateVenueAsync(new("Hall", "MYS", "UTC"), "venue-3", default));
        var timezone = await Assert.ThrowsAsync<DomainException>(() => admin.CreateVenueAsync(new("Hall", "MY", "Mars/Base"), "venue-4", default));

        Assert.Equal(("Hall", "MY"), (created.Name, created.CountryCode));
        Assert.Equal(created.VenueId, replay.VenueId);
        Assert.Equal(("IDEMPOTENCY_KEY_REUSED", 409), (conflict.Code, conflict.StatusCode));
        Assert.Single(await admin.GetVenuesAsync(default));
        Assert.Equal("VENUE_COUNTRY_INVALID", country.Code);
        Assert.Equal("VENUE_TIMEZONE_INVALID", timezone.Code);
    }

    [Fact]
    public async Task Venue_details_are_saved_and_survive_legacy_updates()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var details = new AdminVenueDetails("Restaurant", ["Italian", " italian "], "Dining", "Group",
            "Bukit Damansara", "Level 3, Example Mall", 3.14, 101.69, "+60 12 345 6789");
        var created = await admin.CreateVenueAsync(new("Hall", "MY", "UTC", Details: details), "venue-details", default);
        Assert.Equal("Restaurant", created.Details?.VenueType);
        Assert.Equal(new[] { "Italian" }, Assert.IsType<string[]>(created.Details?.Cuisines));
        Assert.Equal(details.ContactPhone, created.Details?.ContactPhone);

        var updated = await admin.UpdateVenueAsync("olga", created.VenueId,
            new("Renamed Hall", "MY", "UTC", "Kuala Lumpur", null, "ACTIVE"), created.ETag, default);
        Assert.Equal("Renamed Hall", updated.Name);
        Assert.Equal(details.Address, updated.Details?.Address);
        Assert.Equal(details.ContactPhone, updated.Details?.ContactPhone);

        var error = await Assert.ThrowsAsync<DomainException>(() => admin.UpdateVenueAsync("olga", updated.VenueId,
            new("Renamed Hall", "MY", "UTC", "Kuala Lumpur", null, "ACTIVE", details with { Longitude = null }), updated.ETag, default));
        Assert.Equal("VENUE_COORDINATES_INVALID", error.Code);
    }

    [Fact]
    public async Task Publishing_adds_a_single_default_matching_policy_and_drafts_get_none()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var draft = await admin.CreateEventAsync("olga", new("Draft", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2)), "policy-draft", default);
        var published = await admin.CreateEventAsync("olga", new("Live", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2), Publish: true), "policy-published", default);
        Assert.Equal(published.EventId, Assert.Single(db.EventMatchingPolicies).EventId);

        await admin.PublishEventAsync(draft.EventId, default);
        await admin.PublishEventAsync(draft.EventId, default);

        Assert.Equal(2, db.EventMatchingPolicies.Count());
        Assert.Single(db.EventMatchingPolicies, x => x.EventId == draft.EventId && x.Status == "ACTIVE");
    }

    private static readonly AesIdentityProtector Protector = new(new byte[32]);

    private static async Task<AdminEventService> PilotEventAsync(CoreDbContext db, DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        db.EventRecords.Add(new EventRecord { EventId = "E", Name = "Afterworks", StartsAt = startsAt, EndsAt = endsAt });
        db.EventRecords.Add(new EventRecord { EventId = "F", Name = "Other", StartsAt = startsAt, EndsAt = endsAt });
        foreach (var id in new[] { "A", "B", "C" }) db.MemberProfiles.Add(new MemberProfile { MemberId = id, DisplayName = id, Status = "ACTIVE" });
        db.EventRegistrations.Add(new EventRegistration { EventId = "E", MemberId = "A" });
        db.EventRegistrations.Add(new EventRegistration { EventId = "E", MemberId = "B" });
        db.EventRegistrations.Add(new EventRegistration { EventId = "E", MemberId = "C", Status = "CANCELLED" });
        await db.SaveChangesAsync();
        return new AdminEventService(db, Protector);
    }

    [Fact]
    public async Task Member_checks_in_with_the_venue_QR_and_a_repeat_scan_changes_nothing()
    {
        await using var db = Db();
        var admin = await PilotEventAsync(db, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(3));
        var core = new CoreService(db, Protector);

        var qr = await admin.GetCheckInQrAsync("E", default);
        var first = await core.CheckInAsync("A", "E", new(qr.Token), default);
        var again = await core.CheckInAsync("A", "E", new(qr.Token), default);

        Assert.Equal($"olga://check-in?event_id=E&token={qr.Token}", qr.QrPayload);
        Assert.Equal(22, qr.Token.Length);
        Assert.Equal(("CHECKED_IN", first.CheckedInAt), (again.Status, again.CheckedInAt));
        Assert.Single(db.OutboxEvents, x => x.EventType == "EventRegistrationChanged.v1");
        var otherEvent = (await admin.GetCheckInQrAsync("F", default)).Token;
        foreach (var token in new[] { "", "wrong", otherEvent })
            Assert.Equal("CHECK_IN_TOKEN_INVALID", (await Assert.ThrowsAsync<DomainException>(() => core.CheckInAsync("B", "E", new(token), default))).Code);
        var stranger = await Assert.ThrowsAsync<DomainException>(() => core.CheckInAsync("C", "E", new(qr.Token), default));
        Assert.Equal(("EVENT_REGISTRATION_REQUIRED", 403), (stranger.Code, stranger.StatusCode));
    }

    [Fact]
    public async Task Deferred_ticket_checks_in_the_original_event_without_exposing_its_QR_token()
    {
        await using var db = Db();
        var admin = await PilotEventAsync(db, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(3));
        var core = new CoreService(db, Protector);
        var qr = await admin.GetCheckInQrAsync("E", default);
        var ticket = Assert.IsType<string>(Protector.CreateDeferredCheckInTicket("E", qr.Token));
        Assert.Null(Protector.CreateDeferredCheckInTicket("F", qr.Token));
        Assert.Equal("E", Protector.ResolveDeferredCheckInEventId(ticket));
        Assert.Null(Protector.ResolveDeferredCheckInEventId((ticket[0] == 'A' ? "B" : "A") + ticket[1..]));

        var wrongTicket = Protector.CreateDeferredCheckInTicket("F", Protector.EventCheckInToken("F"));
        var error = await Assert.ThrowsAsync<DomainException>(() => core.CheckInAsync("A", "E", new("deferred:" + wrongTicket), default));
        Assert.Equal("CHECK_IN_TOKEN_INVALID", error.Code);

        var first = await core.CheckInAsync("A", "E", new("deferred:" + ticket), default);
        var replay = await core.CheckInAsync("A", "E", new("deferred:" + ticket), default);
        Assert.Equal(("CHECKED_IN", first.CheckedInAt), (replay.Status, replay.CheckedInAt));
        Assert.Single(db.OutboxEvents, x => x.EventType == "EventRegistrationChanged.v1");
    }

    [Theory]
    [InlineData(3, 6, "CHECK_IN_NOT_OPEN")]
    [InlineData(-6, -1, "CHECK_IN_CLOSED")]
    public async Task Self_check_in_only_works_from_two_hours_before_start_until_the_end(int startHours, int endHours, string code)
    {
        await using var db = Db();
        var admin = await PilotEventAsync(db, DateTimeOffset.UtcNow.AddHours(startHours), DateTimeOffset.UtcNow.AddHours(endHours));
        var token = (await admin.GetCheckInQrAsync("E", default)).Token;

        var error = await Assert.ThrowsAsync<DomainException>(() => new CoreService(db, Protector).CheckInAsync("A", "E", new(token), default));

        Assert.Equal((code, 409), (error.Code, error.StatusCode));
        Assert.Equal("REGISTERED", db.EventRegistrations.Single(x => x.MemberId == "A").Status);
    }

    [Fact]
    public async Task Partner_report_counts_check_ins_no_shows_commits_and_connections_and_exports_csv()
    {
        await using var db = Db();
        var admin = await PilotEventAsync(db, DateTimeOffset.UtcNow.AddHours(-5), DateTimeOffset.UtcNow.AddHours(-1));
        db.EventRegistrations.Single(x => x.MemberId == "A").Status = "CHECKED_IN";
        db.MemberProfiles.Single(x => x.MemberId == "B").DisplayName = "=HYPERLINK(\"x\")";
        db.SocialConnectionRequests.AddRange(
            new ConnectionRequest { RequestId = "r1", SenderMemberId = "A", RecipientMemberId = "B", ContextId = "E", Status = "ACCEPTED", ExpiresAt = DateTimeOffset.UtcNow },
            new ConnectionRequest { RequestId = "r2", SenderMemberId = "B", RecipientMemberId = "A", ContextId = "E", ExpiresAt = DateTimeOffset.UtcNow },
            new ConnectionRequest { RequestId = "r3", SenderMemberId = "A", RecipientMemberId = "C", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        db.SocialConnections.Add(new Connection { MemberLowId = "A", MemberHighId = "B", AcceptedRequestId = "r1" });
        await db.SaveChangesAsync();

        var report = await admin.GetReportAsync("E", default);
        var attendees = await admin.GetAttendeesAsync("E", default);
        var csv = EventCheckIn.ToCsv(report).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal((true, 2, 1, 1, 2, 1, (int?)null), (report.Ended, report.Registrations, report.CheckIns, report.NoShows, report.CommitsSent, report.ConnectionsMade, report.Matches));
        var a = report.Attendees.Single(x => x.MemberId == "A");
        Assert.Equal(("CHECKED_IN", 1, 1, 1), (a.Attendance, a.CommitsSent, a.CommitsReceived, a.ConnectionsMade));
        Assert.Equal("NO_SHOW", report.Attendees.Single(x => x.MemberId == "B").Attendance);
        Assert.DoesNotContain(report.Attendees, x => x.MemberId == "C");
        Assert.True(attendees.Single(x => x.MemberId == "B").NoShow);
        Assert.False(attendees.Single(x => x.MemberId == "A").NoShow);
        Assert.Equal(3, csv.Length);
        Assert.StartsWith("member_id,display_name,headline,attendance,", csv[0]);
        Assert.StartsWith("B,\"'=HYPERLINK(\"\"x\"\")\",,NO_SHOW,", csv.Single(x => x.StartsWith("B,")));
    }

    [Fact]
    public async Task Admin_can_configure_check_in_and_check_in_a_registered_attendee_idempotently()
    {
        await using var db = Db();
        var admin = new AdminEventService(db);
        var evt = await admin.CreateEventAsync("olga", new("Meetup", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), Publish: true), "check-in-event", default);
        db.EventRegistrations.Add(new EventRegistration { EventId = evt.EventId, MemberId = "A" });
        await db.SaveChangesAsync();

        var configured = await admin.UpdateMatchingPolicyAsync(evt.EventId, new(true), default);
        var first = await admin.CheckInAsync("olga", evt.EventId, "A", "adm_test", "first-attempt", default);
        var replay = await admin.CheckInAsync("olga", evt.EventId, "A", "adm_test", "retry", default);
        var disabled = await admin.UpdateMatchingPolicyAsync(evt.EventId, new(false), default);

        Assert.True(configured.CheckInRequired);
        Assert.False(disabled.CheckInRequired);
        Assert.False(db.EventMatchingPolicies.Single().CheckInRequired);
        Assert.Equal("CHECKED_IN", first.Status);
        Assert.Equal(first.CheckedInAt, replay.CheckedInAt);
        Assert.Single(db.Changes, x => x.MemberScopeId == "A" && x.ResourceType == "EVENT_REGISTRATION");
        var audit = Assert.Single(db.AuditEvents);
        Assert.Equal(("adm_test", "olga", evt.EventId, "first-attempt", "EVENT_ATTENDEE_CHECKED_IN"),
            (audit.ActorId, audit.CommunityId, audit.ResourceId, audit.CorrelationId, audit.Action));
    }

    private static CoreDbContext Db() => new(new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static CoreService Core(CoreDbContext db) => new(db, new AesIdentityProtector(new byte[32]));
}
