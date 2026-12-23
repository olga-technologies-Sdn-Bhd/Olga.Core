namespace Olga.Core.Application;

public interface IMemberEntraIdentityRepository
{
    Task BindAsync(string memberId, string emailHash, Guid tenantId, Guid objectId, CancellationToken ct);
}

public sealed class MemberEntraIdentityService(IMemberEntraIdentityRepository repository, IIdentityProtector protector)
{
    public Task BindAsync(string memberId, string email, Guid tenantId, Guid objectId, CancellationToken ct) =>
        repository.BindAsync(memberId, protector.EmailLookupHash(email), tenantId, objectId, ct);
}

public interface IPrivacyDeletionDirectory
{
    Task DeleteAsync(string memberId, CancellationToken ct);
}

public sealed class PrivacyDeletionRetryException(string code, TimeSpan? retryAfter = null) : Exception(code)
{
    public string Code { get; } = code;
    public TimeSpan RetryAfter { get; } = retryAfter ?? TimeSpan.FromMinutes(5);
}

public sealed class PrivacyDeletionOptions
{
    public int CleanupTargetMinutes { get; set; } = 5;
    public int StuckAfterMinutes { get; set; } = 15;
}
