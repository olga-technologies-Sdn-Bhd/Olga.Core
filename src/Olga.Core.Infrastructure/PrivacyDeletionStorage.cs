using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Olga.Core.Application;

namespace Olga.Core.Infrastructure;

public sealed class AzurePrivacyDeletionStorage : IPrivacyDeletionStorage
{
    private readonly BlobServiceClient service;
    private readonly HashSet<string> allowed;
    private readonly string[] profileContainers;

    public AzurePrivacyDeletionStorage(IConfiguration configuration)
    {
        service = new BlobServiceClient(new Uri(configuration["Storage:BlobServiceEndpoint"]
            ?? throw new InvalidOperationException("Storage:BlobServiceEndpoint is required.")),
            new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = configuration["Storage:ManagedIdentityClientId"] ?? configuration["AZURE_CLIENT_ID"]
            }));
        profileContainers = [configuration["Storage:PendingProfileImagesContainerName"] ?? "pending-profile-images",
            configuration["Storage:ProfileImagesContainerName"] ?? "profile-images"];
        allowed = new HashSet<string>(profileContainers, StringComparer.Ordinal)
        {
            configuration["Storage:ChatFilesContainerName"] ?? "chat-files"
        };
        foreach (var container in configuration.GetSection("PrivacyDeletion:AdditionalContainers").GetChildren())
            if (!string.IsNullOrWhiteSpace(container.Value)) allowed.Add(container.Value);
    }

    public async Task DeleteAsync(DeletionBlob blob, CancellationToken ct)
    {
        if (!allowed.Contains(blob.ContainerName) || string.IsNullOrWhiteSpace(blob.BlobPath))
            throw new InvalidOperationException("PRIVACY_STORAGE_CONTAINER_NOT_ALLOWED");
        var container = service.GetBlobContainerClient(blob.ContainerName);
        // Remove snapshots/current first; a versioned account may turn the current object into a previous version.
        await container.GetBlobClient(blob.BlobPath).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: ct);
        // Include versions: deleting only the current object can leave previous content accessible.
        await foreach (var item in container.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.Version, prefix: blob.BlobPath, cancellationToken: ct))
        {
            if (item.Name != blob.BlobPath || item.VersionId is null) continue;
            await container.GetBlobClient(item.Name).WithVersion(item.VersionId)
                .DeleteIfExistsAsync(cancellationToken: ct);
        }
    }

    public async Task DeleteProfileImagesAsync(string memberId, CancellationToken ct)
    {
        var prefix = $"members/{Uri.EscapeDataString(memberId)}/";
        foreach (var name in profileContainers.Distinct(StringComparer.Ordinal))
        {
            var container = service.GetBlobContainerClient(name);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // Delete as we enumerate; Azure continuation tokens are independent of removed objects.
            await foreach (var item in container.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.Version, prefix: prefix, cancellationToken: ct))
            {
                if (seen.Add(item.Name)) await DeleteAsync(new(name, item.Name), ct);
            }
        }
    }
}
