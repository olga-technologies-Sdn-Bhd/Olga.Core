using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed class AesIdentityProtector(byte[] masterKey) : IIdentityProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] encryptionKey = DeriveKey(masterKey, "olga:identity:encryption:v1");
    private readonly byte[] lookupKey = DeriveKey(masterKey, "olga:identity:lookup:v1");
    private readonly byte[] checkInKey = DeriveKey(masterKey, "olga:event-check-in:v1");
    private readonly DeferredCheckInTickets deferredCheckIn = new(masterKey);

    public string? CreateDeferredCheckInTicket(string eventId, string token)
    {
        if (token.Length > 64 || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(EventCheckInToken(eventId)))) return null;
        return deferredCheckIn.Issue(eventId);
    }

    public string? ResolveDeferredCheckInEventId(string? ticket) => deferredCheckIn.Resolve(ticket);

    public ProtectedIdentity ProtectEmail(string memberId, string value, bool isPrimary)
    {
        var normalized = NormalizeEmail(value);
        var at = normalized.LastIndexOf('@');
        var hint = $"{normalized[0]}***{normalized[at..]}";
        return Protect("EMAIL", memberId, normalized, hint.Length <= 80 ? hint : hint[..80], isPrimary, true);
    }

    public ProtectedIdentity ProtectPhone(string memberId, string value, bool isPrimary, bool isVerified = false)
    {
        var normalized = NormalizePhone(value);
        var visible = Math.Min(4, normalized.Length - 1);
        var hint = new string('*', normalized.Length - visible) + normalized[^visible..];
        return Protect("PHONE", memberId, normalized, hint, isPrimary, isVerified);
    }

    public string EmailLookupHash(string email) => LookupHash("EMAIL", NormalizeEmail(email));
    public string PhoneLookupHash(string phone) => LookupHash("PHONE", NormalizePhone(phone));
    public string PhoneVerificationRequestHash(string phone, string code) => LookupHash("PHONE_VERIFICATION", $"{NormalizePhone(phone)}\n{code}");
    public byte[] ProtectContactLabel(string ownerMemberId, string contactRecordId, string label) =>
        Protect("CONTACT_LABEL", $"{ownerMemberId}:{contactRecordId}", label.Trim(), "", false, false).SubjectCiphertext;
    public string UnprotectContactLabel(string ownerMemberId, string contactRecordId, byte[] ciphertext) =>
        Unprotect($"{ownerMemberId}:{contactRecordId}", "CONTACT_LABEL", ciphertext);
    public byte[] ProtectContactField(string ownerMemberId, string contactRecordId, string fieldName, string value) =>
        Protect($"CONTACT_{fieldName}", $"{ownerMemberId}:{contactRecordId}", value.Trim(), "", false, false).SubjectCiphertext;
    public string CreateInvitationToken(string ownerMemberId, string batchId, string linkId, string idempotencyKey) =>
        Convert.ToHexString(HMACSHA256.HashData(lookupKey, Encoding.UTF8.GetBytes($"INVITATION\n{ownerMemberId}\n{batchId}\n{linkId}\n{idempotencyKey}"))).ToLowerInvariant();

    // 16 bytes of HMAC, base64url: 22 characters that fit easily in a QR code.
    public string EventCheckInToken(string eventId) =>
        Convert.ToBase64String(HMACSHA256.HashData(checkInKey, Encoding.UTF8.GetBytes($"EVENT_CHECK_IN\n{eventId}"))[..16]).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public ProtectedIdentity ProtectSubject(string owner, string provider, string subject) =>
        Protect(provider, owner, subject, "", false, false);

    // Bound to the device, so Unprotect(deviceId, provider, ciphertext) reads it back.
    public ProtectedIdentity ProtectPushToken(string deviceId, string provider, string token) => Protect(provider, deviceId, token, "", false, false);

    public string Unprotect(string memberId, string provider, byte[] envelope)
    {
        if (envelope.Length <= 1 + NonceSize + TagSize || envelope[0] != 1) throw new CryptographicException("Unsupported identity ciphertext.");
        var nonce = envelope.AsSpan(1, NonceSize);
        var tag = envelope.AsSpan(1 + NonceSize, TagSize);
        var ciphertext = envelope.AsSpan(1 + NonceSize + TagSize);
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(encryptionKey, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData(provider, memberId));
        try { return Encoding.UTF8.GetString(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private ProtectedIdentity Protect(string provider, string memberId, string normalized, string hint, bool isPrimary, bool isVerified)
    {
        var plaintext = Encoding.UTF8.GetBytes(normalized);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(encryptionKey, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(provider, memberId));

        var envelope = new byte[1 + NonceSize + TagSize + ciphertext.Length];
        envelope[0] = 1;
        nonce.CopyTo(envelope, 1);
        tag.CopyTo(envelope, 1 + NonceSize);
        ciphertext.CopyTo(envelope, 1 + NonceSize + TagSize);
        CryptographicOperations.ZeroMemory(plaintext);

        return new ProtectedIdentity(provider, LookupHash(provider, normalized), envelope, hint, isPrimary, isVerified);
    }

    private string LookupHash(string provider, string normalized) =>
        Convert.ToHexString(HMACSHA256.HashData(lookupKey, Encoding.UTF8.GetBytes($"{provider}\n{normalized}"))).ToLowerInvariant();

    private static string NormalizeEmail(string value)
    {
        var candidate = value.Trim().ToLowerInvariant();
        if (candidate.Length is 0 or > 254) throw new DomainException("MEMBER_EMAIL_INVALID");
        try
        {
            var parsed = new MailAddress(candidate);
            if (!string.Equals(parsed.Address, candidate, StringComparison.Ordinal)) throw new DomainException("MEMBER_EMAIL_INVALID");
            return candidate;
        }
        catch (FormatException) { throw new DomainException("MEMBER_EMAIL_INVALID"); }
    }

    private static string NormalizePhone(string value)
    {
        var candidate = value.Trim();
        if (candidate.Length is < 9 or > 16 || candidate[0] != '+' || candidate[1] == '0' || candidate[1..].Any(c => !char.IsAsciiDigit(c)))
            throw new DomainException("MEMBER_PHONE_INVALID");
        return candidate;
    }

    private static byte[] AssociatedData(string provider, string memberId) => Encoding.UTF8.GetBytes($"{provider}\n{memberId}");

    private static byte[] DeriveKey(byte[] masterKey, string purpose)
    {
        if (masterKey.Length != 32) throw new ArgumentException("Identity protection master key must be 32 bytes.", nameof(masterKey));
        return HMACSHA256.HashData(masterKey, Encoding.UTF8.GetBytes(purpose));
    }
}
