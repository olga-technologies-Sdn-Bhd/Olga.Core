using System.Security.Cryptography;
using Olga.Core.Domain;

namespace Olga.Core.Application;

// A device can confirm acceptance for 24 hours even after IAM removes the session.
// No lookup by email, member ID or idempotency key. Only a digest is retained.
public sealed class DeletionReceiptService(ICoreStore store)
{
    private const string Scope = "privacy.deletion.receipt";
    private const string Actor = "deletion-receipt";

    private static string? Digest(string token)
    {
        Span<byte> bytes = stackalloc byte[32];
        return token.Length == 44 && Convert.TryFromBase64String(token, bytes, out var count) && count == 32
            ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : null;
    }

    // Called inside the privacy command transaction. EventCommandReplay saves
    // this row with the response and never runs the command again on replay.
    public void Record(string token, string requestKey)
    {
        var hash = Digest(token) ?? throw new DomainException("DELETION_RECEIPT_INVALID", 400);
        var now = DateTimeOffset.UtcNow;
        store.Add(new IdempotencyRecord
        {
            Scope = Scope, ActorId = Actor, IdempotencyKey = hash,
            RequestHash = KeyHash(requestKey), StatusCode = 202, ResponseRef = "accepted",
            CreatedAt = now, ExpiresAt = now.AddHours(24)
        });
    }

    public bool WasAccepted(string authorization, string requestKey)
    {
        const string prefix = "DeletionReceipt ";
        if (!authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            requestKey.Length is 0 or > 128 || Digest(authorization[prefix.Length..]) is not { } hash) return false;
        var now = DateTimeOffset.UtcNow;
        var keyHash = KeyHash(requestKey);
        return store.IdempotencyRecords.Any(x => x.Scope == Scope && x.ActorId == Actor &&
            x.IdempotencyKey == hash && x.RequestHash == keyHash && x.StatusCode == 202 && x.ExpiresAt > now);
    }

    private static string KeyHash(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
}
