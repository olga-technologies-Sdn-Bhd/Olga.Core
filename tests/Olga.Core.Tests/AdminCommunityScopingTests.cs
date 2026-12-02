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
