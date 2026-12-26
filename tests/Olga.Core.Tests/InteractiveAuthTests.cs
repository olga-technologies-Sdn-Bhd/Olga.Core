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

    private InteractiveAuth Service(CoreDbContext db) => new(db, protector, new Tickets(),
        new MemberSessionService(sessions, TimeProvider.System, new MemberSessionOptions()),
        new MemberEntraIdentityService(bindings, protector), keys, TimeProvider.System);

    private async Task<string> Resolve(InteractiveAuth auth, VerifiedLogin login)
    {
        var challenge = keys.Challenge(TimeProvider.System);
        await auth.ResolveAsync(challenge.Nonce, login, Guid.NewGuid().ToString(), default);
        return challenge.Ticket;
    }

    [Theory]
    [InlineData("APPLE", "apple-subject")]
    [InlineData("GOOGLE", "google-subject")]
    [InlineData("PHONE", "+60123456789")]
    [InlineData("EMAIL", "user@example.org")]
    public async Task Verification_waits_for_confirmation_and_retries_do_not_duplicate_accounts(string provider, string subject)
    {
        await using var db = Database();
        var auth = Service(db);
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
        await Assert.ThrowsAsync<DomainException>(() => auth.CompleteAsync(request, true, "different", "community", default));

        var existing = await Resolve(auth, login);
        var last = sessions.LastHash;
        Assert.Equal("EXISTING_MEMBER", (await auth.InspectAsync(existing, default)).Status);
        Assert.Equal(last, sessions.LastHash);
        var signedIn = await auth.CompleteAsync(new(existing), false, "signin", "community", default);
        Assert.Equal(created.MemberId, signedIn.MemberId);
        Assert.NotEqual(created.SessionToken, signedIn.SessionToken);
        Assert.Single(db.MemberIdentities);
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
