using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class IntentVisibilityTests
{
    private static readonly AesIdentityProtector IdentityProtector = new(Enumerable.Repeat((byte)7, 32).ToArray());

    [Fact]
    public async Task Field_visibility_defaults_to_connected_with_version_zero()
    {
        await using var db = Db();
        var service = Service(db);

        var page = await service.GetFieldVisibilityAsync("A", default);

        var item = Assert.Single(page.Items);
        Assert.Equal(("INTENT", "CONNECTED", (DateTimeOffset?)null, "\"0\""), (item.FieldCode, item.Audience, item.UpdatedAt, item.ETag));
        Assert.Equal("\"0\"", page.ETag);
    }

    [Fact]
    public async Task Saving_visibility_creates_then_updates_the_row_with_a_new_etag_sync_change_and_audit()
    {
        await using var db = Db();
        var service = Service(db);

        var created = await service.SetFieldVisibilityAsync("A", "INTENT", new("PRIVATE"), "\"0\"", "corr-1", default);
        var updated = await service.SetFieldVisibilityAsync("A", "INTENT", new("CONNECTED"), created.ETag, "corr-2", default);

        Assert.Equal(("PRIVATE", "\"1\""), (created.Audience, created.ETag));
        Assert.Equal(("CONNECTED", "\"2\""), (updated.Audience, updated.ETag));
        Assert.Equal("CONNECTED", Assert.Single(db.FieldVisibilities).Audience);
        Assert.Equal(2, db.Changes.Count(x => x.ResourceType == "PROFILE" && x.MemberScopeId == "A" && x.PayloadJson!.Contains("field_visibility")));
        Assert.Equal(["corr-1", "corr-2"], db.AuditEvents.Where(x => x.ActorType == "MEMBER" && x.Action == "PROFILE_FIELD_VISIBILITY_CHANGED").Select(x => x.CorrelationId).OrderBy(x => x).ToArray());
        Assert.Equal(updated.ETag, (await service.GetFieldVisibilityAsync("A", default)).ETag);
    }

    [Theory]
    [InlineData("INTENT", "MEMBERS")]
    [InlineData("INTENT", "MATCHED")]
    [InlineData("INTENT", null)]
    [InlineData("INTENT", "private")]
    [InlineData("HEADLINE", "PRIVATE")]
    public async Task Invalid_field_or_audience_is_rejected(string fieldCode, string? audience)
    {
        await using var db = Db();

        var error = await Assert.ThrowsAsync<DomainException>(() => Service(db).SetFieldVisibilityAsync("A", fieldCode, new(audience), "\"0\"", "corr", default));

        Assert.Equal(("FIELD_VISIBILITY_INVALID", 400), (error.Code, error.StatusCode));
        Assert.Empty(db.FieldVisibilities);
    }

    [Fact]
    public async Task Missing_if_match_is_428_and_a_stale_one_is_412()
    {
        await using var db = Db();
        var service = Service(db);

        var missing = await Assert.ThrowsAsync<DomainException>(() => service.SetFieldVisibilityAsync("A", "INTENT", new("PRIVATE"), null, "corr", default));
        var badCreate = await Assert.ThrowsAsync<DomainException>(() => service.SetFieldVisibilityAsync("A", "INTENT", new("PRIVATE"), "\"3\"", "corr", default));
        await service.SetFieldVisibilityAsync("A", "INTENT", new("PRIVATE"), "\"0\"", "corr", default);
        var stale = await Assert.ThrowsAsync<DomainException>(() => service.SetFieldVisibilityAsync("A", "INTENT", new("CONNECTED"), "\"0\"", "corr", default));
        var garbage = await Assert.ThrowsAsync<DomainException>(() => service.SetFieldVisibilityAsync("A", "INTENT", new("CONNECTED"), "abc", "corr", default));

        Assert.Equal(("IF_MATCH_REQUIRED", 428), (missing.Code, missing.StatusCode));
        Assert.All(new[] { badCreate, stale, garbage }, x => Assert.Equal(("ETAG_MISMATCH", 412), (x.Code, x.StatusCode)));
        Assert.Equal("PRIVATE", Assert.Single(db.FieldVisibilities).Audience);
    }

    [Fact]
    public async Task Connected_viewer_sees_the_intent_by_default()
    {
        await using var db = Db();
        Seed(db, connected: true);

        var profile = await Service(db, Intents()).GetVisibleProfileAsync("B", "A", default);

        Assert.Equal("Looking for a packaging partner", profile.Intent?.Text);
    }

    [Fact]
    public async Task Private_intent_is_hidden_from_a_connected_viewer_but_not_from_the_member()
    {
        await using var db = Db();
        Seed(db, connected: true);
        var service = Service(db, Intents());
        await service.SetFieldVisibilityAsync("A", "INTENT", new("PRIVATE"), "\"0\"", "corr", default);

        Assert.Null((await service.GetVisibleProfileAsync("B", "A", default)).Intent);
        Assert.NotNull((await service.GetVisibleProfileAsync("A", "A", default)).Intent);
    }

    [Fact]
    public async Task A_viewer_who_is_not_connected_never_sees_the_intent()
    {
        await using var db = Db();
        Seed(db, connected: false);

        var profile = await Service(db, Intents()).GetVisibleProfileAsync("B", "A", default);

        Assert.Null(profile.Intent);
        Assert.Null(profile.DisplayName);
    }

    [Theory]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    public async Task A_block_in_either_direction_hides_the_intent(string blocker, string blocked)
    {
        await using var db = Db();
        Seed(db, connected: true);
        db.MemberBlocks.Add(new MemberBlock { BlockerMemberId = blocker, BlockedMemberId = blocked });
        await db.SaveChangesAsync();

        Assert.Null((await Service(db, Intents()).GetVisibleProfileAsync("B", "A", default)).Intent);
    }

    [Fact]
    public async Task Intent_is_the_latest_live_want_and_ignores_processing_inactive_and_expired_ones()
    {
        await using var db = Db();
        Seed(db, connected: false);
        var now = DateTimeOffset.UtcNow;
        var intents = new[]
        {
            Intent("old-want", "WANT", "MATCH_READY", now.AddDays(-3), now.AddDays(30)),
            Intent("new-want", "WANT", "MATCH_READY", now.AddDays(-1), now.AddDays(30)),
            Intent("newest-offer", "OFFER", "MATCH_READY", now, now.AddDays(30)),
            Intent("processing", "WANT", "PROCESSING", now, now.AddDays(30)),
            Intent("inactive", "WANT", "INACTIVE", now, now.AddDays(30)),
            Intent("expired", "WANT", "MATCH_READY", now, now.AddDays(-1)),
        };

        var profile = await Service(db, intents).GetVisibleProfileAsync("A", "A", default);

        Assert.Equal(("new-want", now.AddDays(-1)), (profile.Intent!.Text, profile.Intent.UpdatedAt));
    }

    [Fact]
    public async Task Offer_is_shown_when_there_is_no_live_want_and_nothing_when_there_is_no_live_intent()
    {
        await using var db = Db();
        Seed(db, connected: false);
        var now = DateTimeOffset.UtcNow;

        var offerOnly = await Service(db, [Intent("offer", "OFFER", "MATCH_READY", now, now.AddDays(1))]).GetVisibleProfileAsync("A", "A", default);
        var none = await Service(db, [Intent("failed", "WANT", "FAILED", now, now.AddDays(1))]).GetVisibleProfileAsync("A", "A", default);

        Assert.Equal("offer", offerOnly.Intent?.Text);
        Assert.Null(none.Intent);
    }

    [Fact]
    public void Visibility_maps_to_core_profile_field_visibility_with_a_concurrency_version()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql("Host=localhost;Database=model_check;Username=model_check").UseSnakeCaseNamingConvention().Options;
        using var db = new CoreDbContext(options);
        var entity = db.Model.FindEntityType(typeof(ProfileFieldVisibility))!;

        Assert.Equal(("core", "profile_field_visibility"), (entity.GetSchema(), entity.GetTableName()));
        Assert.Equal(["member_id", "field_code"], entity.FindPrimaryKey()!.Properties.Select(x => x.GetColumnName()).ToArray());
        Assert.True(entity.FindProperty(nameof(ProfileFieldVisibility.RowVersion))!.IsConcurrencyToken);
        Assert.Equal("row_version", entity.FindProperty(nameof(ProfileFieldVisibility.RowVersion))!.GetColumnName());
    }

    private static void Seed(CoreDbContext db, bool connected)
    {
        db.MemberProfiles.AddRange(
            new MemberProfile { MemberId = "A", DisplayName = "A", Status = "ACTIVE", Visibility = "MEMBERS" },
            new MemberProfile { MemberId = "B", DisplayName = "B", Status = "ACTIVE", Visibility = "MEMBERS" });
        if (connected) db.SocialConnections.Add(new Connection { MemberLowId = "A", MemberHighId = "B", AcceptedRequestId = "R" });
        db.SaveChanges();
    }

    private static ExportIntent[] Intents() =>
        [Intent("Looking for a packaging partner", "WANT", "MATCH_READY", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30))];

    private static ExportIntent Intent(string text, string type, string status, DateTimeOffset createdAt, DateTimeOffset expiresAt) =>
        new($"intent-{text}", "GENERAL", type, text, status, null, null, null, expiresAt, createdAt);

    private static CoreDbContext Db() => new(new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // The in-memory store has no nlp.nlp_intent; this hands the service fixed intents and forwards everything else.
    private static CoreService Service(CoreDbContext db, IReadOnlyList<ExportIntent>? intents = null) =>
        new(intents is null ? db : IntentStore.Create(db, intents), IdentityProtector);

    public class IntentStore : DispatchProxy
    {
        private ICoreStore inner = null!;
        private IReadOnlyList<ExportIntent> intents = [];

        public static ICoreStore Create(ICoreStore inner, IReadOnlyList<ExportIntent> intents)
        {
            var proxy = Create<ICoreStore, IntentStore>();
            var store = (IntentStore)(object)proxy;
            store.inner = inner; store.intents = intents;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(ICoreStore.GetMemberIntentsAsync)) return Task.FromResult(intents);
            try { return targetMethod.Invoke(inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
        }
    }
}
