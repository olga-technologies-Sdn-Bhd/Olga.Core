using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record VerifiedLogin(string Provider, string Subject, string? Name = null, Guid? Tenant = null,
    Guid? ObjectId = null, string? Code = null, string? Audience = null, string? ClaimedEmail = null);
public sealed record PendingLogin(VerifiedLogin Identity, string? MemberId)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewBinding { get; init; }
}
public sealed record LoginRow(byte[] Ciphertext, DateTimeOffset ExpiresAt);
public interface ILoginRepository
{
    Task SaveAsync(string memberId, string hash, string proofHash, byte[] ciphertext, DateTimeOffset expires, CancellationToken ct);
    // A null operation reads the result. Otherwise only the same logical operation may retry.
    Task<LoginRow> GetAsync(string hash, string? operation, CancellationToken ct);
}
public sealed class LoginKeys(byte[] secret)
{
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    public string Derive(string value) => Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes("olga:interactive:v1:" + value))).ToLowerInvariant();
    public static string TicketHash(string? ticket) => ticket is { Length: 64 } && ticket.All(char.IsAsciiHexDigit)
        ? Hash(ticket) : throw new DomainException("VERIFICATION_EXPIRED", 403);
    public LoginChallenge Challenge(TimeProvider time)
    {
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var nonce = Hash(ticket);
        var state = nonce + "." + time.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds();
        return new(ticket, nonce, state + "." + Derive("apple:" + state));
    }

    public string AppleNonce(string state, TimeProvider time)
    {
        var parts = state.Split('.');
        if (parts.Length != 3 || parts[0].Length != 64 || !long.TryParse(parts[1], out var expires) ||
            expires <= time.GetUtcNow().ToUnixTimeSeconds() ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[2]),
                Encoding.UTF8.GetBytes(Derive("apple:" + parts[0] + "." + parts[1]))))
            throw new DomainException("VERIFICATION_EXPIRED", 403);
        return parts[0];
    }
}

public sealed class InteractiveAuth(ICoreStore store, IIdentityProtector protector, ILoginRepository repository,
    MemberSessionService sessions, MemberEntraIdentityService entra, LoginKeys keys, TimeProvider clock, AppReviewAccess? review = null)
{
    private string NewMemberId(string hash) => "mem_" + keys.Derive("member:" + hash)[..32];

    private ProtectedIdentity Identity(string owner, VerifiedLogin login) => login.Provider switch
    {
        "EMAIL" => protector.ProtectEmail(owner, login.Subject, true),
        "PHONE" => protector.ProtectPhone(owner, login.Subject, true, true),
        "APPLE" or "GOOGLE" => protector.ProtectSubject(owner, login.Provider, login.Subject) with { IsPrimary = true, IsVerified = true },
        _ => throw new DomainException("INVALID_PROVIDER")
    };

    private MemberIdentity? Find(VerifiedLogin login)
    {
        var hash = Identity("lookup", login).SubjectHash;
        var identity = store.Identities.SingleOrDefault(x => x.Provider == login.Provider && x.ProviderSubjectHash == hash);
        if (identity is null) return null;
        var account = store.Accounts.SingleOrDefault(x => x.MemberId == identity.MemberId);
        if (account?.DeletedAt != null) throw new DomainException("MEMBER_DELETION_PENDING", 409);
        if (account?.Status != "ACTIVE" || identity.Status != "ACTIVE") throw new DomainException("MEMBER_NOT_ACTIVE", 403);
        return identity;
    }

    public async Task ResolveAsync(string hash, VerifiedLogin login, string proof, CancellationToken ct)
    {
        var member = Find(login);
        // A provider email hint is never sufficient to sign into an existing email account.
        if (member is null && login.ClaimedEmail is { Length: > 0 } email &&
            Find(new VerifiedLogin("EMAIL", email)) is not null)
            throw new DomainException("MEMBER_IDENTITY_ALREADY_LINKED", 409);
        await SaveAsync(hash, new PendingLogin(login, member?.MemberId), proof, ct);
    }

    public async Task ResolveReviewAsync(string hash, string? email, string? code, CancellationToken ct)
    {
        if (review is null) throw new DomainException("REVIEW_CODE_INVALID", 403);
        review.Verify(email, code);
        var login = new VerifiedLogin("EMAIL", AppReviewAccess.Email);
        var identity = Find(login);
        review.RequireMember(identity);
        var binding = review.Binding(hash);
        await SaveAsync(hash, new PendingLogin(login, identity!.MemberId) { ReviewBinding = binding }, binding, ct);
    }

    private async Task SaveAsync(string hash, PendingLogin pending, string proof, CancellationToken ct)
    {
        var encrypted = protector.ProtectSubject(hash, "LOGIN", JsonSerializer.Serialize(pending));
        await repository.SaveAsync(pending.MemberId ?? NewMemberId(hash), hash, keys.Derive("proof:" + pending.Identity.Provider + ":" + proof),
            encrypted.SubjectCiphertext, clock.GetUtcNow().AddMinutes(5), ct);
    }

    private PendingLogin Read(string hash, LoginRow row) =>
        JsonSerializer.Deserialize<PendingLogin>(protector.Unprotect(hash, "LOGIN", row.Ciphertext))!;

    public async Task<LoginResolution> InspectAsync(string ticket, CancellationToken ct)
    {
        var hash = LoginKeys.TicketHash(ticket);
        var row = await repository.GetAsync(hash, null, ct);
        var pending = Read(hash, row);
        if (pending.MemberId is null) return new("NEW_MEMBER", pending.Identity.Name, row.ExpiresAt);
        var name = store.Profiles.Where(x => x.MemberId == pending.MemberId).Select(x => x.DisplayName).SingleOrDefault();
        return new("EXISTING_MEMBER", name, row.ExpiresAt);
    }

    public async Task<VerifiedLogin> VerifyOwnerAsync(string purpose, string member, string provider, string ticket, string key, CancellationToken ct)
    {
        var hash = LoginKeys.TicketHash(ticket);
        var row = await repository.GetAsync(hash, LoginKeys.Hash(purpose + ":" + member + ":" + key), ct);
        var p = Read(hash, row);
        if (p.ReviewBinding != null || p.Identity.Provider != provider || p.MemberId != member || Find(p.Identity)?.MemberId != member)
            throw new DomainException("CONTACT_ACCOUNT_MISMATCH", 403);
        return p.Identity;
    }

    public async Task<MemberLookupResponse> CompleteAsync(LoginConfirmation request, bool create, string key, string community, CancellationToken ct)
    {
        var hash = LoginKeys.TicketHash(request.Ticket);
        var name = request.DisplayName?.Trim();
        if (create && (!request.AcceptedTerms || string.IsNullOrWhiteSpace(name) || name.Length > 150))
            throw new DomainException("PROFILE_INVALID");
        var operation = LoginKeys.Hash(JsonSerializer.Serialize(new { create, key, name, community }));
        var row = await repository.GetAsync(hash, operation, ct);
        var pending = Read(hash, row);
        if (create != (pending.MemberId is null)) throw new DomainException("AUTH_INTENT_MISMATCH", 409);
        var login = pending.Identity;
        var memberId = pending.MemberId ?? NewMemberId(hash);
        using var actor = CurrentActor.Use(memberId);
        if (create)
        {
            var identity = Identity(memberId, login);
            await store.CreateMemberAsync(new NewMemberRegistration(memberId, community, "en", name!,
                null, null, null, "MEMBERS", 25m, [identity]), ct);
        }
        var verified = Find(login);
        if (verified is null || verified.MemberId != memberId) throw new DomainException("IDENTITY_CHANGED", 409);
        var provider = login.Provider;
        if (pending.ReviewBinding is not null)
        {
            if (review is null || review.Binding(hash) != pending.ReviewBinding)
                throw new DomainException("VERIFICATION_EXPIRED", 403);
            review.RequireMember(verified);
            provider = AppReviewAccess.Provider;
        }
        else
        {
            if (verified.VerifiedAt is null) await store.MarkIdentityVerifiedAsync(verified.Id, memberId, ct);
            if (login.Provider == "EMAIL") await entra.BindAsync(memberId, login.Subject, login.Tenant!.Value, login.ObjectId!.Value, ct);
            if (login.Provider is "GOOGLE" or "APPLE" && login.ClaimedEmail is { Length: > 0 } address)
            {
                // Only the signed, email_verified claim is supplied here. Never
                // turn a contact hint into an EMAIL login or an Entra account.
                var email = protector.ProtectEmail(memberId, address, false);
                if (verified.ProviderEmailHash != email.SubjectHash || verified.DisplayHint != email.DisplayHint)
                {
                    verified.ProviderEmailHash = email.SubjectHash;
                    verified.DisplayHint = email.DisplayHint;
                    await store.SaveAsync(ct);
                }
            }
        }
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        var contacts = store.Identities.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.VerifiedAt != null)
            .Select(x => x.Provider).ToArray();
        var session = await sessions.IssueConfirmedAsync(memberId, provider, keys.Derive("session:" + hash + operation), row.ExpiresAt.AddMinutes(-5), ct);
        return new(memberId, profile.DisplayName, profile.Status, $"\"{profile.Version}\"",
            contacts.Contains("EMAIL") || verified.ProviderEmailHash != null, contacts.Contains("PHONE"), session.Token, session.ExpiresAt) { SocialProvider = contacts.FirstOrDefault(x => x is "APPLE" or "GOOGLE") };
    }
}
