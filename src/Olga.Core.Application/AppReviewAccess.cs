using System.Security.Cryptography;
using System.Text;
using Olga.Core.Domain;

namespace Olga.Core.Application;

// One pre-provisioned, verified account. Never accept a member ID from the client.
public sealed class AppReviewAccess
{
    public const string Email = "olga.applereview@gmail.com";
    public const string Provider = "APP_REVIEW";
    public const string SessionMarker = "ses_review_";
    private readonly LoginKeys keys;
    private readonly TimeProvider clock;
    private readonly string? memberId;
    private readonly string? credential;
    private readonly object gate = new();
    private readonly Queue<DateTimeOffset> failures = new();

    public AppReviewAccess(string? memberId, string? code, LoginKeys keys, TimeProvider clock)
    {
        this.keys = keys;
        this.clock = clock;
        if (string.IsNullOrWhiteSpace(memberId) || !ValidFormat(code)) return;
        this.memberId = memberId;
        credential = keys.Derive("review-credential:" + memberId + ":" + code);
    }

    public bool Enabled => credential != null;
    private static bool ValidFormat(string? value) => value is { Length: 8 } && value.All(char.IsAsciiDigit);
    private static DomainException Invalid() => new("REVIEW_CODE_INVALID", 403);

    public void Verify(string? email, string? code)
    {
        if (credential is null || !string.Equals(email?.Trim(), Email, StringComparison.OrdinalIgnoreCase)
            || !ValidFormat(code)) throw Invalid();

        // A single account-wide limit per replica, in addition to the interactive route's IP limit.
        lock (gate)
        {
            var now = clock.GetUtcNow();
            while (failures.TryPeek(out var first) && first <= now.AddMinutes(-1)) failures.Dequeue();
            if (failures.Count >= 5) throw new DomainException("AUTH_RATE_LIMITED", 429);
            var supplied = keys.Derive("review-credential:" + memberId + ":" + code);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(credential), Encoding.ASCII.GetBytes(supplied))) return;
            failures.Enqueue(now);
            throw Invalid();
        }
    }

    public void RequireMember(MemberIdentity? identity)
    {
        if (!Enabled || identity?.VerifiedAt is null || identity.MemberId != memberId) throw Invalid();
    }

    // Bind outstanding confirmations and sessions to this configuration without persisting the code.
    public string Binding(string hash) => Enabled ? keys.Derive("review-ticket:" + credential + ":" + hash) : throw Invalid();
    public string SessionPrefix(string member) => Enabled && member == memberId
        ? SessionMarker + keys.Derive("review-session:" + credential)[..16] + "_" : throw Invalid();

    public bool AcceptsSession(MemberSessionIdentity session) => Enabled && session.MemberId == memberId
        && session.SessionId.StartsWith(SessionPrefix(session.MemberId), StringComparison.Ordinal);
}
