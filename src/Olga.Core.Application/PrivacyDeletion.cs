using Olga.Core.Domain;

namespace Olga.Core.Application;

public static class PrivacyDeletionEvidence
{
    public static IReadOnlyList<string> Domains { get; } = Array.AsReadOnly(
        new[] { "STORAGE", "CHAT", "NLP", "SOCIAL", "EVENT", "PROFILE", "IAM", "ANALYTICS", "AUDIT" });

    public static bool IsComplete(IEnumerable<PrivacyRequestTask> tasks)
    {
        var rows = tasks.ToArray();
        return Domains.All(domain => rows.Any(x => x.DomainCode == domain && x.ActionType == "DELETE" &&
            x.Status == "COMPLETED" && x.CompletedAt != null &&
            (domain == "IAM" ? x.EvidenceCode == "CORE_DELETE_V3" :
                x.EvidenceCode is "CORE_DELETE_V1" or "CORE_DELETE_V2" || domain == "ANALYTICS" && x.EvidenceCode == "EXTERNAL_ANALYTICS_ERASURE_VERIFIED")));
    }
}

public sealed record DeletionBlob(string ContainerName, string BlobPath);

public interface IPrivacyDeletionStorage
{
    Task DeleteAsync(DeletionBlob blob, CancellationToken ct);
    Task DeleteProfileImagesAsync(string memberId, CancellationToken ct);
}

public interface IPrivacyDeletionRepository
{
    Task<IReadOnlyList<string>> FindPendingAsync(int limit, CancellationToken ct);
    // Session locks prevent competing processors; each domain commits independently of blob IO.
    Task ProcessAsync(string requestId, Func<string, IReadOnlyList<DeletionBlob>, CancellationToken, Task> deleteBlobs, CancellationToken ct);
}

public sealed class PrivacyDeletionService(IPrivacyDeletionRepository repository, IPrivacyDeletionStorage storage)
{
    public Task<IReadOnlyList<string>> FindPendingAsync(CancellationToken ct) => repository.FindPendingAsync(25, ct);

    public Task ProcessAsync(string requestId, CancellationToken ct) => repository.ProcessAsync(requestId, async (memberId, blobs, token) =>
    {
        foreach (var blob in blobs) await storage.DeleteAsync(blob, token);
        // Enumerate the entire prefix, including originals and the unreferenced 256px derivative.
        await storage.DeleteProfileImagesAsync(memberId, token);
    }, ct);
}
