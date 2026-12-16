using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class HostedEventCommandTests
{
    [Fact]
    public async Task Invitee_can_read_etag_and_cannot_accept_after_cancellation()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.MemberAccounts.AddRange(new MemberAccount { MemberId = "host", CommunityId = "olga" },
            new MemberAccount { MemberId = "guest", CommunityId = "olga" });
        db.EventRecords.Add(new EventRecord { EventId = "event", HostMemberId = "host", Origin = "MEMBER",
            CommunityId = "olga", Status = "PUBLISHED", EndsAt = DateTimeOffset.UtcNow.AddDays(1) });
        await db.SaveChangesAsync();
        var authoring = new AdminEventService(db);
        var hosted = new HostedEventService(db, authoring);
        await hosted.InviteAsync("host", "event", new HostedEventInvitationRequest(["guest"]), "\"1\"", default);
        var invitation = await hosted.GetInvitationAsync("guest", "event", default);
        Assert.Equal("\"1\"", invitation.ETag);
        await authoring.CancelEventAsync("olga", "event", default(CancellationToken));
        var error = await Assert.ThrowsAsync<DomainException>(() => hosted.DecideInvitationAsync("guest", "event", true, invitation.ETag, default));
        Assert.Equal("EVENT_NOT_AVAILABLE", error.Code);
    }

    [Fact]
    public async Task Accept_rejects_a_full_event_without_changing_the_invitation()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.MemberAccounts.Add(new MemberAccount { MemberId = "guest", CommunityId = "olga" });
        db.EventRecords.Add(new EventRecord { EventId = "event", CommunityId = "olga", Capacity = 1,
            Status = "PUBLISHED", EndsAt = DateTimeOffset.UtcNow.AddDays(1) });
        db.EventRegistrations.AddRange(
            new EventRegistration { EventId = "event", MemberId = "confirmed", Status = "REGISTERED" },
            new EventRegistration { EventId = "event", MemberId = "guest", Status = "INVITED", Source = "HOST_INVITE" });
        await db.SaveChangesAsync();
        var hosted = new HostedEventService(db, new AdminEventService(db));
        var error = await Assert.ThrowsAsync<DomainException>(() => hosted.DecideInvitationAsync("guest", "event", true, "\"1\"", default));
        Assert.Equal("EVENT_CAPACITY_EXCEEDED", error.Code);
        Assert.Equal("INVITED", (await hosted.GetInvitationAsync("guest", "event", default)).Status);
    }

    [Fact]
    public async Task Replay_returns_original_response_and_rejects_key_reuse()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var command = new EventCommandReplay(db);
        var executions = 0;
        Task<string> Execute(string value) => command.ExecuteAsync("test", "host", "key", "event", value, 200,
            () => Task.FromResult($"{value}-{++executions}"), default);

        Assert.Equal("publish-1", await Execute("publish"));
        Assert.Equal("publish-1", await Execute("publish"));
        var error = await Assert.ThrowsAsync<DomainException>(() => Execute("cancel"));
        Assert.Equal("IDEMPOTENCY_KEY_REUSED", error.Code);
        Assert.Equal(1, executions);
    }
}
