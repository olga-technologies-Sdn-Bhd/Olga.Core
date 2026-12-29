using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class InteractiveAuthTests
{
    [Theory]
    [InlineData("""{"name":{"firstName":" Ada ","lastName":" Lovelace "}}""", "Ada Lovelace")]
    [InlineData("""{"name":{"lastName":"Chen"}}""", "Chen")]
    [InlineData("""{"name":{"firstName":" "}}""", null)]
    [InlineData("""{"name":{"firstName":42}}""", null)]
    [InlineData("invalid", null)]
    [InlineData(null, null)]
    public void Apple_web_name_is_an_optional_suggestion(string? user, string? expected)
        => Assert.Equal(expected, Olga.Core.Api.SocialIdentity.AppleDisplayName(user));

    private readonly LoginKeys keys = new(new byte[32]);
    private readonly AesIdentityProtector protector = new(new byte[32]);
    private readonly TestMemberSessions sessions = new();
    private readonly Bindings bindings = new();

    private static CoreDbContext Database() => new(new DbContextOptionsBuilder<CoreDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private MemberSessionService SessionService(AppReviewAccess? review = null) =>
        new(sessions, TimeProvider.System, new MemberSessionOptions(), review);

    private InteractiveAuth Service(CoreDbContext db, AppReviewAccess? review = null, Tickets? tickets = null) =>
        new(db, protector, tickets ?? new Tickets(), SessionService(review),
            new MemberEntraIdentityService(bindings, protector), keys, TimeProvider.System, review);

    [Fact]
    public async Task Review_signin_is_pinned_to_an_existing_verified_member_and_cannot_prove_ownership()
    {
        await using var db = Database();
        var regular = Service(db);
        var email = new VerifiedLogin("EMAIL", AppReviewAccess.Email, Tenant: Guid.NewGuid(), ObjectId: Guid.NewGuid());
        var member = await regular.CompleteAsync(new(await Resolve(regular, email), "Demo", true), true, "create", "demo", default);
        var code = new string('0', 8);
        var review = new AppReviewAccess(member.MemberId, code, keys, TimeProvider.System);
        var tickets = new Tickets();
        var auth = Service(db, review, tickets);

        async Task<string> ReviewTicket()
        {
            var challenge = keys.Challenge(TimeProvider.System);
            await auth.ResolveReviewAsync(challenge.Nonce, AppReviewAccess.Email, code, default);
            return challenge.Ticket;
        }

        var ticket = await ReviewTicket();
        Assert.Equal("EXISTING_MEMBER", (await auth.InspectAsync(ticket, default)).Status);
        var signedIn = await auth.CompleteAsync(new(ticket), false, "signin", "demo", default);
        Assert.Equal(member.MemberId, signedIn.MemberId);
        Assert.Equal(signedIn.SessionToken, (await auth.CompleteAsync(new(ticket), false, "signin", "demo", default)).SessionToken);
        Assert.NotNull(await SessionService(review).ValidateAsync(signedIn.SessionToken!, default));
        Assert.Null(await SessionService().ValidateAsync(signedIn.SessionToken!, default));
        Assert.NotNull(await SessionService().ValidateAsync(member.SessionToken!, default));

        var rotated = new AppReviewAccess(member.MemberId, new string('1', 8), keys, TimeProvider.System);
        Assert.Null(await SessionService(rotated).ValidateAsync(signedIn.SessionToken!, default));
        var pending = await ReviewTicket();
        await Assert.ThrowsAsync<DomainException>(() => Service(db, rotated, tickets).CompleteAsync(new(pending), false, "signin", "demo", default));
        var owner = await ReviewTicket();
        await Assert.ThrowsAsync<DomainException>(() => auth.VerifyOwnerAsync("delete", member.MemberId, "EMAIL", owner, "delete", default));
        var signup = await ReviewTicket();
        await Assert.ThrowsAsync<DomainException>(() => auth.CompleteAsync(new(signup, "New", true), true, "signup", "demo", default));

        var wrong = new AppReviewAccess("mem_other", code, keys, TimeProvider.System);
        await Assert.ThrowsAsync<DomainException>(() => Service(db, wrong).ResolveReviewAsync(keys.Challenge(TimeProvider.System).Nonce, AppReviewAccess.Email, code, default));
        var identity = Assert.Single(db.MemberIdentities);
        identity.VerifiedAt = null;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(ReviewTicket);
        Assert.Single(db.MemberAccounts);
    }

    [Fact]
    public async Task Review_fails_closed_and_throttles_failed_guesses()
    {
        await using var db = Database();
        var code = new string('0', 8);
        Assert.False(new AppReviewAccess(null, code, keys, TimeProvider.System).Enabled);
        Assert.False(new AppReviewAccess("mem_demo", "invalid!", keys, TimeProvider.System).Enabled);
        var review = new AppReviewAccess("mem_demo", code, keys, TimeProvider.System);
        var hash = keys.Challenge(TimeProvider.System).Nonce;
        await Assert.ThrowsAsync<DomainException>(() => Service(db, review).ResolveReviewAsync(hash, AppReviewAccess.Email, code, default));
        Assert.Empty(db.MemberAccounts);
        Assert.Throws<DomainException>(() => review.Verify("other@example.org", code));
        for (var i = 0; i < 5; i++)
            Assert.Equal("REVIEW_CODE_INVALID", Assert.Throws<DomainException>(() => review.Verify(AppReviewAccess.Email, new string('1', 8))).Code);
        Assert.Equal("AUTH_RATE_LIMITED", Assert.Throws<DomainException>(() => review.Verify(AppReviewAccess.Email, code)).Code);
    }

    private async Task<string> Resolve(InteractiveAuth auth, VerifiedLogin login)
    {
        var challenge = keys.Challenge(TimeProvider.System);
        await auth.ResolveAsync(challenge.Nonce, login, Guid.NewGuid().ToString(), default);
        return challenge.Ticket;
    }

    [Theory]
    [InlineData("APPLE", "apple-subject", false)]
    [InlineData("GOOGLE", "google-subject", false)]
    [InlineData("PHONE", "+60123456789", false)]
    [InlineData("EMAIL", "user@example.org", false)]
    [InlineData("APPLE", "apple-subject", true)]
    [InlineData("GOOGLE", "google-subject", true)]
    [InlineData("PHONE", "+60123456789", true)]
    [InlineData("EMAIL", "user@example.org", true)]
    public async Task Verification_waits_for_confirmation_and_retries_do_not_duplicate_accounts(string provider, string subject, bool reviewEnabled)
    {
        await using var db = Database();
        var review = reviewEnabled ? new AppReviewAccess("mem_demo", new string('0', 8), keys, TimeProvider.System) : null;
        var auth = Service(db, review);
        var login = new VerifiedLogin(provider, subject, Tenant: Guid.NewGuid(), ObjectId: Guid.NewGuid());
        var ticket = await Resolve(auth, login);
        Assert.Equal("NEW_MEMBER", (await auth.InspectAsync(ticket, default)).Status);
        Assert.Empty(db.MemberAccounts);
        Assert.Null(sessions.LastHash);
        var request = new LoginConfirmation(ticket, "Ada", true);
        await Assert.ThrowsAsync<DomainException>(() => auth.CompleteAsync(request with { AcceptedTerms = false }, true, "create", "community", default));
        var created = await auth.CompleteAsync(request, true, "create", "community", default);
        var retry = await auth.CompleteAsync(request, true, "create", "community", default);
        Assert.NotNull(created.SessionToken);
        Assert.Equal(created.SessionToken, retry.SessionToken);
        Assert.Single(db.MemberAccounts);
        Assert.Equal(provider == "EMAIL", bindings.Bound);
        var profile = await new CoreService(db, protector).GetOwnProfileAsync(created.MemberId, default);
        Assert.Equal(provider == "EMAIL", profile.EmailVerified);
        Assert.Equal(provider == "PHONE", profile.PhoneVerified);
        Assert.Equal(provider == "EMAIL", !string.IsNullOrEmpty(profile.EmailHint));
        Assert.Equal(provider == "PHONE", !string.IsNullOrEmpty(profile.PhoneHint));
        await Assert.ThrowsAsync<DomainException>(() => auth.CompleteAsync(request, true, "different", "community", default));

        var existing = await Resolve(auth, login);
        var last = sessions.LastHash;
        Assert.Equal("EXISTING_MEMBER", (await auth.InspectAsync(existing, default)).Status);
        Assert.Equal(last, sessions.LastHash);
        var signedIn = await auth.CompleteAsync(new(existing), false, "signin", "community", default);
        Assert.Equal(created.MemberId, signedIn.MemberId);
        Assert.NotEqual(created.SessionToken, signedIn.SessionToken);
        Assert.NotNull(await SessionService(review).ValidateAsync(signedIn.SessionToken!, default));
        Assert.NotNull(await SessionService().ValidateAsync(signedIn.SessionToken!, default));
        Assert.Single(db.MemberIdentities);
    }

    [Theory]
    [InlineData("APPLE", "relay@privaterelay.appleid.com")]
    [InlineData("GOOGLE", "member@example.org")]
    public async Task Verified_social_email_is_a_profile_contact_without_creating_an_email_login(string provider, string email)
    {
        await using var db = Database();
        var auth = Service(db);
        var login = new VerifiedLogin(provider, "provider-subject", ClaimedEmail: email);
        var created = await auth.CompleteAsync(new(await Resolve(auth, login), "Member", true), true, "create", "demo", default);
        Assert.True(created.EmailVerified);
        var profile = await new CoreService(db, protector).GetOwnProfileAsync(created.MemberId, default);
        Assert.True(profile.EmailVerified);
        Assert.Equal(protector.ProtectEmail(created.MemberId, email, false).DisplayHint, profile.EmailHint);
        var identity = Assert.Single(db.MemberIdentities);
        Assert.Equal(provider, identity.Provider);
        Assert.Equal(protector.EmailLookupHash(email), identity.ProviderEmailHash);
        Assert.False(bindings.Bound);
    }

    [Theory]
    [InlineData("APPLE")]
    [InlineData("GOOGLE")]
    public async Task Existing_social_member_gets_contact_on_next_verified_sign_in(string provider)
    {
        await using var db = Database();
        var auth = Service(db);
        var login = new VerifiedLogin(provider, "provider-subject");
        var created = await auth.CompleteAsync(new(await Resolve(auth, login), "Member", true), true, "create", "demo", default);
        Assert.False(created.EmailVerified);
        var ticket = await Resolve(auth, login with { ClaimedEmail = "member@example.org" });
        var signedIn = await auth.CompleteAsync(new(ticket), false, "signin", "demo", default);
        Assert.Equal(created.MemberId, signedIn.MemberId);
        Assert.True(signedIn.EmailVerified);
        Assert.Single(db.MemberIdentities);
    }

    [SciDatabaseFact]
    public async Task First_verified_social_login_can_save_email_after_the_database_advances_the_identity_version()
    {
        await using var source = Npgsql.NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("OLGA_SCI_TEST_POSTGRES")!);
        await using var guard = source.CreateCommand("SELECT current_database()");
        Assert.True(await guard.ExecuteScalarAsync() is string name && name.EndsWith("_test", StringComparison.Ordinal));
        foreach (var provider in new[] { "APPLE", "GOOGLE" })
        {
            await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>().UseNpgsql(source).Options);
            var id = Guid.NewGuid().ToString("N");
            var email = id + "@example.org";
            var identity = protector.ProtectSubject(id, provider, id) with { IsPrimary = true, IsVerified = false };
            await ((ICoreStore)db).CreateMemberAsync(new(id, "olga", "en", "Member", null, null, null, "MEMBERS", 25m, [identity]), default);
            var auth = Service(db);
            var ticket = await Resolve(auth, new(provider, id, ClaimedEmail: email));
            var signedIn = await auth.CompleteAsync(new(ticket), false, "signin", "olga", default);
            Assert.Equal(id, signedIn.MemberId);
            Assert.True(signedIn.EmailVerified);
            var saved = await db.MemberIdentities.AsNoTracking().SingleAsync(x => x.MemberId == id);
            Assert.NotNull(saved.VerifiedAt);
            Assert.Equal(protector.EmailLookupHash(email), saved.ProviderEmailHash);
        }
    }

    [Theory]
    [InlineData("APPLE")]
    [InlineData("GOOGLE")]
    public async Task Social_deletion_requires_the_same_identity_and_blocks_subsequent_login(string provider)
    {
        await using var db = Database();
        var auth = Service(db);
        var login = new VerifiedLogin(provider, "subject");
        var created = await auth.CompleteAsync(new(await Resolve(auth, login), "Ada", true), true, "create", "community", default);
        Assert.Equal(provider, created.SocialProvider);
        var other = await Resolve(auth, new(provider, "other"));
        await Assert.ThrowsAsync<DomainException>(() => auth.VerifyOwnerAsync("delete", created.MemberId, provider, other, "delete", default));
        var proof = await Resolve(auth, login);
        var owner = await auth.VerifyOwnerAsync("delete", created.MemberId, provider, proof, "delete", default);
        await Assert.ThrowsAsync<DomainException>(() => auth.CompleteAsync(new(proof), false, "signin", "community", default));
        var service = new CoreService(db, protector);
        var request = new PrivacyRequestCreate("DELETE", true, new(provider, provider, proof));
        await Assert.ThrowsAsync<DomainException>(() => service.CreatePrivacyRequestAsync(created.MemberId, request, default));
        var result = await service.CreatePrivacyRequestAsync(created.MemberId, request, default, owner);
        Assert.Equal("PROCESSING", result.Status);
        var blocked = await Assert.ThrowsAsync<DomainException>(() => Resolve(auth, login));
        Assert.Equal("MEMBER_DELETION_PENDING", blocked.Code);
    }

    [Fact]
    public async Task Phone_signin_does_not_bypass_Apple_revocation_for_linked_accounts()
    {
        await using var db = Database();
        var auth = Service(db);
        var apple = await Resolve(auth, new("APPLE", "apple-subject"));
        var created = await auth.CompleteAsync(new(apple, "Ada", true), true, "create", "community", default);
        const string number = "+60123456789";
        var phone = protector.ProtectPhone(created.MemberId, number, false, true);
        db.MemberIdentities.Add(new MemberIdentity
        {
            MemberId = created.MemberId, Provider = phone.Provider, ProviderSubjectHash = phone.SubjectHash,
            ProviderSubjectCiphertext = phone.SubjectCiphertext, VerifiedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var ticket = await Resolve(auth, new("PHONE", number));
        var result = await auth.CompleteAsync(new(ticket), false, "signin", "community", default);
        Assert.Equal("APPLE", result.SocialProvider);
        var service = new CoreService(db, protector);
        var request = new PrivacyRequestCreate("DELETE", true, new("PHONE", number, "phone-proof"));
        var error = await Assert.ThrowsAsync<DomainException>(() => service.CreatePrivacyRequestAsync(result.MemberId, request, default));
        Assert.Equal("APPLE_VERIFICATION_REQUIRED", error.Code);
        Assert.Equal("ACTIVE", Assert.Single(db.MemberAccounts).Status);
    }

    [Fact]
    public void Apple_callback_requires_the_original_signed_state()
    {
        var challenge = keys.Challenge(TimeProvider.System);
        Assert.Equal(challenge.Nonce, keys.AppleNonce(challenge.State, TimeProvider.System));
        Assert.Throws<DomainException>(() => keys.AppleNonce(challenge.State + "x", TimeProvider.System));
    }

    private sealed class Bindings : IMemberEntraIdentityRepository
    {
        public bool Bound { get; private set; }
        public Task BindAsync(string memberId, string emailHash, Guid tenantId, Guid objectId, CancellationToken ct)
        {
            Bound = true;
            return Task.CompletedTask;
        }
    }

    private sealed class Tickets : ILoginRepository
    {
        private readonly Dictionary<string, (LoginRow Row, string? Operation)> rows = [];
        public Task SaveAsync(string memberId, string hash, string proofHash, byte[] ciphertext, DateTimeOffset expires, CancellationToken ct)
        {
            rows.Add(hash, (new(ciphertext, expires), null));
            return Task.CompletedTask;
        }

        public Task<LoginRow> GetAsync(string hash, string? operation, CancellationToken ct)
        {
            var item = rows[hash];
            if (item.Operation != null && item.Operation != operation) throw new DomainException("VERIFICATION_EXPIRED", 403);
            rows[hash] = (item.Row, operation);
            return Task.FromResult(item.Row);
        }
    }
}
