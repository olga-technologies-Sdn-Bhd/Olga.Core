using System.Security.Cryptography;
using System.Text.Json;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record VenueImageStatus(string? Status, bool HasApprovedImage, string ETag);

public sealed class VenueImageService(ICoreStore store, IProfileImageStorage storage)
{
    public const int MaximumBytes = 5 * 1024 * 1024;
    public const string UploadedEvent = "VenueImageUploaded.v1";
    public const string RemovedEvent = "VenueImageRemoved.v1";

    public VenueImageStatus ReadStatus(string company, string venueId)
    {
        var venue = Find(company, venueId, false);
        var latest = Images(venueId).OrderByDescending(x => x.VenueImagePk).Select(x => x.Status).FirstOrDefault();
        return new(latest, Images(venueId).Any(x => x.Status == "APPROVED"), Version(venue));
    }

    public Task<Stream> ReadApprovedAsync(string company, string venueId, CancellationToken ct)
    {
        var venue = Find(company, venueId, false);
        var approved = Images(venueId).Where(x => x.Status == "APPROVED").OrderByDescending(x => x.VenueImagePk).FirstOrDefault()
            ?? throw new DomainException("VENUE_IMAGE_NOT_FOUND", 404);
        return storage.OpenReadAsync(DisplayPath(venue.CommunityId, venueId, approved.ImageId), ct);
    }

    public async Task<(Stream Content, string ETag)> ReadMemberApprovedAsync(string memberId, string venueId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var approved = (from venue in store.Venues
                        join image in store.VenueImages on venue.VenueId equals image.VenueId
                        where venue.VenueId == venueId && venue.Status == "ACTIVE" && image.Status == "APPROVED"
                            && store.Accounts.Any(member => member.MemberId == memberId && (member.CommunityId == venue.CommunityId || venue.Availability == "PLATFORM" || store.Events.Any(e => e.VenueId == venueId && e.CommunityId == member.CommunityId && (e.Status == "PUBLISHED" || e.Status == "ACTIVE") && e.EndsAt > DateTimeOffset.UtcNow))
                                && member.Status == "ACTIVE" && member.DeletedAt == null)
                        orderby image.VenueImagePk descending
                        select new { venue.CommunityId, image.ImageId, image.RowVersion }).FirstOrDefault()
            ?? throw new DomainException("VENUE_IMAGE_NOT_FOUND", 404);
        var content = await storage.OpenReadAsync(DisplayPath(approved.CommunityId, venueId, approved.ImageId), ct);
        return (content, FormattableString.Invariant($"\"{approved.ImageId}-{approved.RowVersion}\""));
    }

    public Task<VenueImageStatus> UploadAsync(string company, string venueId, byte[] bytes, string type,
        string key, string? version, string actor, string correlation, CancellationToken ct)
    {
        if (bytes.Length is <= 0 or > MaximumBytes) throw new DomainException("VENUE_IMAGE_SIZE_INVALID", 413);
        type = type.Trim().ToLowerInvariant();
        if (type is not ("image/jpeg" or "image/png" or "image/webp")) throw new DomainException("VENUE_IMAGE_TYPE_INVALID", 415);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var imageId = "vim_" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { company, venueId, actor, key })))[..32];
        return store.RunEventWriteAsync("event-write:" + venueId, null, async () =>
        {
            var venue = Find(company, venueId);
            var prior = Images(venueId).SingleOrDefault(x => x.ImageId == imageId);
            if (prior is not null)
            {
                if (prior.ContentSha256 != sha || prior.ContentType != type) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                return ReadStatus(company, venueId);
            }
            RequireVersion(venue, version);
            await using var content = new MemoryStream(bytes, writable: false);
            await storage.UploadAsync(OriginalPath(company, venueId, imageId, sha), content, type, ct);
            store.Add(new VenueImage { VenueId = venueId, ImageId = imageId, ContentType = type, ContentSha256 = sha });
            store.Add(new OutboxEvent { AggregateType = "VENUE_IMAGE", AggregateId = imageId, EventType = UploadedEvent,
                PayloadJson = JsonSerializer.Serialize(new { community_id = company, venue_id = venueId, image_id = imageId }) });
            venue.UpdatedAt = DateTimeOffset.UtcNow;
            AddAudit(company, venueId, actor, correlation, "VENUE_IMAGE_UPLOADED");
            await store.SaveAsync(ct);
            return ReadStatus(company, venueId);
        }, ct);
    }

    public async Task<VenueImageStatus> RemoveAsync(string company, string venueId, string? version, string actor, string correlation, CancellationToken ct)
    {
        var venue = Find(company, venueId);
        RequireVersion(venue, version);
        foreach (var image in Images(venueId).Where(x => x.Status != "REMOVED").ToArray())
        {
            image.Status = "REMOVED";
            image.UpdatedAt = DateTimeOffset.UtcNow;
            store.Add(new OutboxEvent { AggregateType = "VENUE_IMAGE", AggregateId = image.ImageId, EventType = RemovedEvent,
                PayloadJson = JsonSerializer.Serialize(new { community_id = company, venue_id = venueId, image_id = image.ImageId }) });
        }
        venue.UpdatedAt = DateTimeOffset.UtcNow;
        AddAudit(company, venueId, actor, correlation, "VENUE_IMAGE_REMOVED");
        await store.SaveAsync(ct);
        return new("REMOVED", false, Version(venue));
    }

    public static string OriginalPath(string company, string venueId, string imageId, string sha) => $"venue/{company}/{venueId}/{imageId}/{sha}/original";
    public static string DisplayPath(string company, string venueId, string imageId) => $"venue/{company}/{venueId}/{imageId}/display.webp";
    private IQueryable<VenueImage> Images(string id) => store.VenueImages.Where(x => x.VenueId == id);
    private Venue Find(string company, string id, bool ownerOnly = true) => store.Venues.SingleOrDefault(x => x.VenueId == id && (x.CommunityId == company || (!ownerOnly && (x.Availability == "PLATFORM" || store.Events.Any(e => e.CommunityId == company && e.VenueId == id)))))
        ?? throw new DomainException("VENUE_NOT_FOUND", 404);
    private static string Version(Venue venue) => FormattableString.Invariant($"\"{venue.RowVersion}\"");
    private static void RequireVersion(Venue venue, string? actual)
    {
        if (string.IsNullOrWhiteSpace(actual)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (actual != Version(venue)) throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
    }
    private void AddAudit(string company, string venueId, string actor, string correlation, string action) =>
        store.Add(new AuditEvent { CommunityId = company, ResourceId = venueId, ResourceType = "VENUE", ActorId = actor,
            CorrelationId = correlation, Action = action });
}
