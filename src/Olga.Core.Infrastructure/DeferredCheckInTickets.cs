using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Olga.Core.Application;

namespace Olga.Core.Infrastructure;

// The install ticket is an encrypted, expiring capability, distinct from the venue QR.
internal sealed class DeferredCheckInTickets(byte[] masterKey)
{
    private readonly byte[] key = HMACSHA256.HashData(masterKey, "olga:deferred-check-in:v1"u8);

    public string? Issue(string eventId)
    {
        if (!ValidId(eventId)) return null;

        var expiry = DateTimeOffset.UtcNow.Add(EventCheckIn.DeferredTicketLifetime).ToUnixTimeSeconds();
        var plaintext = Encoding.UTF8.GetBytes(expiry.ToString(CultureInfo.InvariantCulture) + "\n" + eventId);
        var envelope = new byte[28 + plaintext.Length];
        RandomNumberGenerator.Fill(envelope.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(envelope.AsSpan(0, 12), plaintext, envelope.AsSpan(28), envelope.AsSpan(12, 16));
        return Convert.ToBase64String(envelope).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public string? Resolve(string? ticket)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 256 ||
            !ticket.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        try
        {
            var base64 = ticket.Replace('-', '+').Replace('_', '/');
            var envelope = Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='));
            if (envelope.Length <= 28) return null;
            var plaintext = new byte[envelope.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), plaintext);
            var parts = Encoding.UTF8.GetString(plaintext).Split('\n');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var until) ||
                until <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || !ValidId(parts[1])) return null;
            return parts[1];
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static bool ValidId(string id) => id.Length is >= 1 and <= 64 &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

