using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;
using SkiaSharp;

namespace Olga.Core.Worker;

public sealed record VenueImageUpload(
    [property: JsonPropertyName("community_id")] string CommunityId,
    [property: JsonPropertyName("venue_id")] string VenueId,
    [property: JsonPropertyName("image_id")] string ImageId)
{
    public static VenueImageUpload? TryParse(IntegrationEventEnvelope envelope)
    {
        if (envelope.EventType is not (VenueImageService.UploadedEvent or VenueImageService.RemovedEvent) || envelope.AggregateType != "VENUE_IMAGE") return null;
        try
        {
            var upload = envelope.Data.Deserialize<VenueImageUpload>();
            return upload is { CommunityId.Length: > 0 and <= 64, VenueId.Length: > 0 and <= 64, ImageId.Length: > 0 and <= 64 }
                && upload.ImageId == envelope.AggregateId ? upload : null;
        }
        catch (JsonException) { return null; }
    }
}

public sealed class VenueImageProcessor(CoreDbContext db, IProfileImageStorage storage, IImageModerationClient moderation)
{
    public async Task<bool> ProcessAsync(VenueImageUpload upload, CancellationToken ct)
    {
        var row = await FindAsync(upload, ct);
        if (row is null || row.Status != "PENDING") return true;
        var original = VenueImageService.OriginalPath(upload.CommunityId, row.VenueId, row.ImageId, row.ContentSha256);
        var scan = await storage.GetMalwareScanResultAsync(original, ct);
        if (scan == MalwareScanResult.Pending) return false;
        if (scan != MalwareScanResult.Clean)
        {
            await SaveResultAsync(row, scan == MalwareScanResult.Malicious ? "REJECTED" : "FAILED", ct);
            return true;
        }

        try
        {
            await using var source = await storage.OpenReadAsync(original, ct);
            var bytes = await SafeImageDecoder.ReadBoundedAsync(source, VenueImageService.MaximumBytes, ct);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != row.ContentSha256 || !MatchesType(bytes, row.ContentType))
                throw new InvalidImageException("VENUE_IMAGE_SIGNATURE_INVALID");
            using var decoded = SafeImageDecoder.Decode(bytes);
            var normalized = SafeImageDecoder.NormalizeForModeration(decoded);
            var verdict = await moderation.AnalyzeAsync(normalized, ct);
            if (!verdict.Allowed)
            {
                await SaveResultAsync(row, "REJECTED", ct);
                return true;
            }
            using var bounded = SafeImageDecoder.Decode(normalized);
            using var display = SKImage.FromBitmap(bounded);
            using var webp = display.Encode(SKEncodedImageFormat.Webp, 85) ?? throw new InvalidImageException("VENUE_IMAGE_ENCODING_FAILED");
            await using var derivative = new MemoryStream(webp.ToArray(), writable: false);
            await storage.UploadAsync(VenueImageService.DisplayPath(upload.CommunityId, row.VenueId, row.ImageId), derivative, "image/webp", ct);
        }
        catch (InvalidImageException)
        {
            await SaveResultAsync(row, "REJECTED", ct);
            return true;
        }

        try { await SaveResultAsync(row, "APPROVED", ct); }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            await RemoveAsync(upload, ct);
            throw;
        }
        return true;
    }

    public async Task RemoveAsync(VenueImageUpload upload, CancellationToken ct)
    {
        var row = await FindAsync(upload, ct);
        if (row?.Status != "REMOVED") return;
        await storage.DeleteIfExistsAsync(VenueImageService.DisplayPath(upload.CommunityId, row.VenueId, row.ImageId), ct);
        await storage.DeleteIfExistsAsync(VenueImageService.OriginalPath(upload.CommunityId, row.VenueId, row.ImageId, row.ContentSha256), ct);
    }

    public async Task MarkFailedAsync(VenueImageUpload upload, CancellationToken ct)
    {
        var row = await FindAsync(upload, ct);
        if (row?.Status == "PENDING") await SaveResultAsync(row, "FAILED", ct);
    }

    private Task<VenueImage?> FindAsync(VenueImageUpload upload, CancellationToken ct) =>
        db.Set<VenueImage>().SingleOrDefaultAsync(x => x.ImageId == upload.ImageId && x.VenueId == upload.VenueId
            && db.Set<Venue>().Any(v => v.VenueId == x.VenueId && v.CommunityId == upload.CommunityId), ct);

    private async Task SaveResultAsync(VenueImage row, string status, CancellationToken ct)
    {
        row.Status = status;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.ProcessedAt = row.UpdatedAt;
        await db.SaveChangesAsync(ct);
    }

    private static bool MatchesType(ReadOnlySpan<byte> bytes, string contentType) => contentType switch
    {
        "image/jpeg" => bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }),
        "image/png" => bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }),
        "image/webp" => bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8),
        _ => false
    };
}
