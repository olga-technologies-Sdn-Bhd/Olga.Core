using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class AdminCommunityScopingTests
{
    [Fact]
    public async Task Stable_id_lookup_does_not_cross_community_boundary()
    {
        await using var db = Database();
        db.EventRecords.Add(new EventRecord { EventId = "evt_other", CommunityId = "other", Name = "Other", StartsAt = DateTimeOffset.UtcNow, EndsAt = DateTimeOffset.UtcNow.AddHours(1) });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() => new AdminEventService(db).GetEventAsync("olga", "evt_other", default));

        Assert.Equal(404, error.StatusCode);
    }

    [Fact]
    public async Task Event_reports_read_only_the_selected_community()
    {
        await using var db = Database();
        var now = DateTimeOffset.UtcNow;
        db.EventRecords.Add(new EventRecord { EventId = "evt_other", CommunityId = "other", Name = "Other", StartsAt = now.AddHours(-2), EndsAt = now.AddHours(-1) });
        await db.SaveChangesAsync();
        var service = new AdminEventService(db);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.GetReportAsync("olga", "evt_other", default));
        Assert.Equal(404, error.StatusCode);
        Assert.Equal("evt_other", (await service.GetReportAsync("other", "evt_other", default)).EventId);
    }

    [Fact]
    public async Task Completion_persists_once_and_does_not_complete_drafts()
    {
        await using var db = Database();
        var now = DateTimeOffset.UtcNow;
        var published = new EventRecord { EventId = "evt_published", CommunityId = "olga", Name = "Published", Status = "PUBLISHED", StartsAt = now.AddHours(-2), EndsAt = now };
        var draft = new EventRecord { EventId = "evt_draft", CommunityId = "olga", Name = "Draft", Status = "DRAFT", StartsAt = now.AddHours(-2), EndsAt = now };
        db.EventRecords.AddRange(published, draft);
        await db.SaveChangesAsync();
        var service = new AdminEventService(db);

        await service.CompleteDueEventAsync("olga", published.EventId, now, default);
        await service.CompleteDueEventAsync("olga", published.EventId, now.AddMinutes(1), default);
        await service.CompleteDueEventAsync("olga", draft.EventId, now, default);

        Assert.Equal("COMPLETED", published.Status);
        Assert.Equal(now, published.UpdatedAt);
        Assert.Equal("DRAFT", draft.Status);
    }

    [Fact]
    public async Task Platform_venues_are_shared_without_leaking_event_details_and_overlap_is_advisory()
    {
        await using var db = Database();
        var now = DateTimeOffset.UtcNow.AddDays(1);
        db.Set<Venue>().AddRange(
            new Venue { VenueId = "global", CommunityId = "olga", Name = "Shared", CountryCode = "MY", Availability = "PLATFORM" },
            new Venue { VenueId = "local", CommunityId = "olga", Name = "Local", CountryCode = "MY" });
        db.EventRecords.Add(new EventRecord { EventId = "other-event", CommunityId = "olga", VenueId = "global", Name = "Other",
            Status = "PUBLISHED", StartsAt = now, EndsAt = now.AddHours(2) });
        await db.SaveChangesAsync();
        var service = new AdminEventService(db);

        var available = Assert.Single(await service.GetVenuesAsync("other", default));
        Assert.Equal("global", available.VenueId);
        Assert.True(available.AvailableForBooking);
        Assert.True(service.CheckVenueOverlap("other", "global", now.AddMinutes(30), now.AddHours(1), null).HasOverlap);
        Assert.False(service.CheckVenueOverlap("other", "global", now.AddHours(2), now.AddHours(3), null).HasOverlap);
        Assert.False(service.CheckVenueOverlap("olga", "global", now, now.AddHours(2), "other-event").HasOverlap);
        Assert.Throws<DomainException>(() => service.CheckVenueOverlap("other", "local", now, now.AddHours(1), null));

        var request = new AdminEventCreateRequest("Independent event", now, now.AddHours(1), VenueId: "global");
        var created = await service.CreateEventAsync("other", request, "shared-venue-create", default);
        Assert.Equal("global", created.VenueId);

        db.Venues.Single(x => x.VenueId == "global").Availability = "COMMUNITY";
        await db.SaveChangesAsync();
        Assert.False(Assert.Single(await service.GetVenuesAsync("other", default)).AvailableForBooking);
        Assert.Equal(created.EventId, (await service.CreateEventAsync("other", request, "shared-venue-create", default)).EventId);
        Assert.Equal("global", (await service.GetEventAsync("other", created.EventId, default)).VenueId);
        await Assert.ThrowsAsync<DomainException>(() => service.CreateEventAsync("other", request, "new-event", default));
    }

    [Fact]
    public async Task Pending_venue_images_are_private_and_never_servable()
    {
        await using var db = Database();
        db.Set<Venue>().Add(new Venue { VenueId = "venue-a", CommunityId = "olga", Name = "Hall", CountryCode = "GB" });
        await db.SaveChangesAsync();
        var service = new VenueImageService(db, new InMemoryProfileImageStorage());
        await service.UploadAsync("olga", "venue-a", [1, 2, 3], "image/png", "image-key", "\"1\"", "admin-a", "request-a", default);
        var pending = service.ReadStatus("olga", "venue-a");
        Assert.Equal("PENDING", pending.Status);
        Assert.False(pending.HasApprovedImage);
        Assert.Single(db.OutboxEvents.Where(x => x.EventType == VenueImageService.UploadedEvent));

        var hidden = await Assert.ThrowsAsync<DomainException>(() => service.ReadApprovedAsync("olga", "venue-a", default));
        Assert.Equal("VENUE_IMAGE_NOT_FOUND", hidden.Code);
        var foreign = Assert.Throws<DomainException>(() => service.ReadStatus("other", "venue-a"));
        Assert.Equal(404, foreign.StatusCode);
    }

    [Fact]
    public async Task Member_venue_photo_serves_the_approved_derivative_only_to_active_members_of_the_community()
    {
        await using var db = Database();
        var venue = new Venue { VenueId = "venue-a", CommunityId = "olga", Name = "Hall", CountryCode = "GB" };
        db.Set<Venue>().Add(venue);
        db.MemberAccounts.AddRange(
            new MemberAccount { MemberId = "member-a", CommunityId = "olga" },
            new MemberAccount { MemberId = "member-b", CommunityId = "other" },
            new MemberAccount { MemberId = "member-c", CommunityId = "olga", Status = "SUSPENDED" },
            new MemberAccount { MemberId = "member-d", CommunityId = "olga", DeletedAt = DateTimeOffset.UtcNow });
        var approved = new VenueImage { VenueId = venue.VenueId, ImageId = "approved", Status = "APPROVED" };
        db.Set<VenueImage>().AddRange(approved, new VenueImage { VenueId = venue.VenueId, ImageId = "pending" });
        await db.SaveChangesAsync();
        var storage = new InMemoryProfileImageStorage();
        byte[] expected = [1, 2, 3];
        await using var derivative = new MemoryStream(expected);
        await storage.UploadAsync(VenueImageService.DisplayPath(venue.CommunityId, venue.VenueId, approved.ImageId), derivative, "image/webp", default);
        var service = new VenueImageService(db, storage);

        var photo = await service.ReadMemberApprovedAsync("member-a", venue.VenueId, default);
        await using (var content = photo.Content)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer);
            Assert.Equal(expected, buffer.ToArray());
        }

        foreach (var memberId in new[] { "member-b", "member-c", "member-d", "unknown" })
        {
            var denied = await Assert.ThrowsAsync<DomainException>(() => service.ReadMemberApprovedAsync(memberId, venue.VenueId, default));
            Assert.Equal("VENUE_IMAGE_NOT_FOUND", denied.Code);
        }

        venue.Availability = "PLATFORM";
        await db.SaveChangesAsync();
        var shared = await service.ReadMemberApprovedAsync("member-b", venue.VenueId, default);
        await using (var content = shared.Content)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer);
            Assert.Equal(expected, buffer.ToArray());
        }
        await Assert.ThrowsAsync<DomainException>(() => service.ReadMemberApprovedAsync("member-c", venue.VenueId, default));

        venue.Status = "RETIRED";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => service.ReadMemberApprovedAsync("member-a", venue.VenueId, default));

        venue.Status = "ACTIVE";
        approved.Status = "REMOVED";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() => service.ReadMemberApprovedAsync("member-a", venue.VenueId, default));
    }

    [Fact]
    public async Task Member_cursor_preserves_tie_order_and_cannot_cross_companies()
    {
        await using var db = Database();
        var now = DateTimeOffset.UtcNow;
        db.MemberAccounts.AddRange(
            new MemberAccount { MemberId = "A", CommunityId = "olga" },
            new MemberAccount { MemberId = "B", CommunityId = "olga" },
            new MemberAccount { MemberId = "C", CommunityId = "other" });
        db.MemberProfiles.AddRange(
            new MemberProfile { MemberId = "A", DisplayName = "A", CreatedAt = now },
            new MemberProfile { MemberId = "B", DisplayName = "B", CreatedAt = now },
            new MemberProfile { MemberId = "C", DisplayName = "C", CreatedAt = now });
        await db.SaveChangesAsync();
        var service = new AdminService(db);

        var first = await service.PageMembersAsync("olga", null, null, null, 1, default);
        Assert.Equal("B", Assert.Single(first.Items).MemberId);
        Assert.NotNull(first.NextCursor);
        var second = await service.PageMembersAsync("olga", null, null, first.NextCursor, 1, default);
        Assert.Equal("A", Assert.Single(second.Items).MemberId);
        Assert.Null(second.NextCursor);
        var error = await Assert.ThrowsAsync<DomainException>(() => service.PageMembersAsync("other", null, null, first.NextCursor, 1, default));
        Assert.Equal("CURSOR_INVALID", error.Code);
    }

    [Fact]
    public async Task Privacy_page_and_detail_only_resolve_names_in_the_request_community()
    {
        await using var db = Database();
        db.MemberAccounts.AddRange(
            new MemberAccount { MemberId = "A", CommunityId = "olga" },
            new MemberAccount { MemberId = "B", CommunityId = "other" });
        db.MemberProfiles.AddRange(
            new MemberProfile { MemberId = "A", DisplayName = "Asha Rao" },
            new MemberProfile { MemberId = "B", DisplayName = "Foreign member" });
        db.MemberPrivacyRequests.AddRange(
            new PrivacyRequest { PrivacyRequestId = "own", MemberId = "A", CommunityId = "olga" },
            new PrivacyRequest { PrivacyRequestId = "foreign-member", MemberId = "B", CommunityId = "olga" });
        await db.SaveChangesAsync();
        var service = new AdminService(db);

        var page = await service.PagePrivacyAsync("olga", "active", null, null, default);
        var own = Assert.Single(page.Items, x => x.PrivacyRequestId == "own");
        var foreign = Assert.Single(page.Items, x => x.PrivacyRequestId == "foreign-member");
        Assert.Equal("Asha Rao", own.MemberDisplayName);
        Assert.Equal("A", own.MemberId);
        Assert.Null(foreign.MemberDisplayName);
        Assert.Equal("B", foreign.MemberId);
        Assert.Equal(own, await service.GetPrivacyRequestAsync("olga", own.PrivacyRequestId, default));
        Assert.Equal(foreign, await service.GetPrivacyRequestAsync("olga", foreign.PrivacyRequestId, default));
    }

    [Fact]
    public async Task Moderation_handoffs_require_escalation_and_cannot_cross_companies()
    {
        await using var db = Database();
        db.Set<ModerationCase>().Add(new ModerationCase { ModerationCaseId = "case_1", CommunityId = "olga", Status = "OPEN" });
        await db.SaveChangesAsync();
        var service = new AdminService(db);
        var initial = await service.GetReportAsync("olga", "case_1", default);
        var assigned = await service.UpdateReportWorkflowAsync("olga", "case_1", "reviewer-a", new("CLAIM", null), initial.ETag, default);
        Assert.Equal("reviewer-a", assigned.AssignedAdminPrincipalId);
        var beforeEscalation = await Assert.ThrowsAsync<DomainException>(() =>
            service.UpdateReportWorkflowAsync("olga", "case_1", "reviewer-b", new("TAKE_ESCALATED", "Specialist review"), assigned.ETag, default));
        Assert.Equal("REPORT_WORKFLOW_CONFLICT", beforeEscalation.Code);
        var escalated = await service.UpdateReportWorkflowAsync("olga", "case_1", "reviewer-a", new("ESCALATE", "Specialist review"), assigned.ETag, default);
        Assert.NotNull(escalated.EscalatedAt);
        var foreign = await Assert.ThrowsAsync<DomainException>(() =>
            service.UpdateReportWorkflowAsync("other", "case_1", "reviewer-b", new("TAKE_ESCALATED", "Specialist review"), escalated.ETag, default));
        Assert.Equal(404, foreign.StatusCode);
        var handedOver = await service.UpdateReportWorkflowAsync("olga", "case_1", "reviewer-b", new("TAKE_ESCALATED", "Specialist review"), escalated.ETag, default);
        Assert.Equal("reviewer-b", handedOver.AssignedAdminPrincipalId);
    }

    [Fact]
    public async Task Statistics_and_idempotency_are_community_scoped()
    {
        await using var db = Database();
        db.MemberAccounts.AddRange(
            new MemberAccount { MemberId = "A", CommunityId = "olga" },
            new MemberAccount { MemberId = "B", CommunityId = "other" });
        db.MemberProfiles.AddRange(
            new MemberProfile { MemberId = "A", DisplayName = "A", Status = "ACTIVE" },
            new MemberProfile { MemberId = "B", DisplayName = "B", Status = "ACTIVE" });
        await db.SaveChangesAsync();
        var events = new AdminEventService(db);
        var request = new AdminEventCreateRequest("Event", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2));

        var olga = await events.CreateEventAsync("olga", request, "same-key", default);
        var other = await events.CreateEventAsync("other", request, "same-key", default);
        var stats = await new AdminService(db).GetStatsAsync("olga", default);

        Assert.NotEqual(olga.EventId, other.EventId);
        Assert.Equal(1, stats.TotalMembers);
    }

    [Fact]
    public async Task Create_rejects_same_idempotency_key_with_changed_payload()
    {
        await using var db = Database();
        var events = new AdminEventService(db);
        var now = DateTimeOffset.UtcNow;
        await events.CreateEventAsync("olga", new AdminEventCreateRequest("First", now.AddDays(1), now.AddDays(2)), "same-key", default);

        var error = await Assert.ThrowsAsync<DomainException>(() => events.CreateEventAsync(
            "olga", new AdminEventCreateRequest("Changed", now.AddDays(1), now.AddDays(2)), "same-key", default));

        Assert.Equal(("IDEMPOTENCY_KEY_REUSED", 409), (error.Code, error.StatusCode));
    }

    [Fact]
    public async Task Existing_resource_mutation_rejects_stale_etag()
    {
        await using var db = Database();
        db.EventRecords.Add(new EventRecord { EventId = "evt_1", CommunityId = "olga", Name = "Event", StartsAt = DateTimeOffset.UtcNow.AddDays(1), EndsAt = DateTimeOffset.UtcNow.AddDays(2), RowVersion = 3 });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() => new AdminEventService(db).PublishEventAsync("olga", "evt_1", "\"2\"", default));

        Assert.Equal(412, error.StatusCode);
    }

    [Fact]
    public async Task Existing_resource_mutation_requires_etag()
    {
        await using var db = Database();
        db.EventRecords.Add(new EventRecord { EventId = "evt_1", CommunityId = "olga", Name = "Event", StartsAt = DateTimeOffset.UtcNow.AddDays(1), EndsAt = DateTimeOffset.UtcNow.AddDays(2) });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() => new AdminEventService(db).PublishEventAsync("olga", "evt_1", null, default));

        Assert.Equal(428, error.StatusCode);
    }

    [Fact]
    public async Task Member_admin_change_uses_selected_community_for_sync()
    {
        await using var db = Database();
        db.MemberAccounts.Add(new MemberAccount { MemberId = "B", CommunityId = "other" });
        db.MemberProfiles.Add(new MemberProfile { MemberId = "B", DisplayName = "B", Status = "ACTIVE" });
        await db.SaveChangesAsync();

        await new AdminService(db).SetMemberStatusAsync("other", "B", new AdminMemberStatusRequest("HIDDEN"), "\"1\"", default);

        Assert.Equal("other", Assert.Single(db.Changes).CommunityId);
    }

    [Fact]
    public async Task Administrative_action_appends_community_audit_event()
    {
        await using var db = Database();

        await new AdminAuditService(db).AppendAsync("adm_1", "olga", "EVENT_CREATED", "EVENT", "evt_1", "correlation_1", default);

        var value = Assert.Single(db.AuditEvents);
        Assert.Equal(("olga", "adm_1", "evt_1"), (value.CommunityId, value.ActorId, value.ResourceId));
        Assert.Equal("SUCCESS", value.Outcome);
    }

    [Fact]
    public async Task Denied_administrative_action_records_denied_outcome()
    {
        await using var db = Database();

        await new AdminAuditService(db).AppendAsync("adm_1", "olga", "ADMIN_OPERATION_DENIED", "HTTP_ROUTE", null, "correlation_1", default, "DENIED");

        Assert.Equal("DENIED", Assert.Single(db.AuditEvents).Outcome);
    }

    private static CoreDbContext Database() => new(new DbContextOptionsBuilder<CoreDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
