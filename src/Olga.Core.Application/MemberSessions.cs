using System.Security.Cryptography;
using System.Text;
namespace Olga.Core.Application;

public sealed record MemberSessionIdentity(string SessionId, string MemberId);
public sealed record IssuedMemberSession(string Token, DateTimeOffset ExpiresAt);
public sealed record MemberSessionOptions(int LifetimeDays = 7);
public interface IMemberSessionRepository
{
    Task CreateAsync(string sessionId, string memberId, string provider, string tokenHash, DateTimeOffset expiresAt, CancellationToken ct);
    Task<MemberSessionIdentity?> FindAsync(string tokenHash, CancellationToken ct);
    Task RevokeAsync(string memberId, string sessionId, CancellationToken ct);
}
public sealed class MemberSessionService(IMemberSessionRepository repository, TimeProvider time, MemberSessionOptions options)
{
    public async Task<IssuedMemberSession> IssueAsync(string memberId, string provider, CancellationToken ct)
    {
        var token = "olg_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var expires = time.GetUtcNow().AddDays(options.LifetimeDays);
        using var actor = CurrentActor.Use(memberId);
        await repository.CreateAsync("ses_" + Guid.NewGuid().ToString("N"), memberId, provider, Hash(token), expires, ct);
        return new(token, expires);
    }
    // The server derives the same token only for retries of the same claimed confirmation.
    public async Task<IssuedMemberSession> IssueConfirmedAsync(string memberId, string provider, string secret, DateTimeOffset issued, CancellationToken ct)
    {
        var token = "olg_" + secret;
        var expires = issued.AddDays(options.LifetimeDays);
        var digest = Hash(token);
        await repository.CreateAsync("ses_" + digest[..32], memberId, provider, digest, expires, ct);
        return new(token, expires);
    }
    public Task<MemberSessionIdentity?> ValidateAsync(string token, CancellationToken ct) =>
        token.Length == 68 && token.StartsWith("olg_", StringComparison.Ordinal)
            ? repository.FindAsync(Hash(token), ct) : Task.FromResult<MemberSessionIdentity?>(null);
    public Task RevokeAsync(string memberId, string sessionId, CancellationToken ct) => repository.RevokeAsync(memberId, sessionId, ct);
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
