using System.Net.Mail;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record AdminDirectoryAccount(Guid ObjectId, string DisplayName, string WorkEmail);
public sealed record AdminDirectoryLookupRequest(string? WorkEmail);
public sealed record AdminCommunityGrantRequest(string? WorkEmail, Guid ObjectId, string? CommunityId);

public interface IAdminDirectory
{
    Task<AdminDirectoryAccount> FindCommunityAdminAsync(string workEmail, CancellationToken ct);
}

public interface IAdminProvisioningRepository
{
    Task GrantCommunityAdminAsync(string tenantId, AdminDirectoryAccount account, string communityId,
        string actorId, string correlationId, CancellationToken ct);
}

public sealed class AdminProvisioningService(IAdminContextService context, IAdminDirectory directory,
    IAdminProvisioningRepository repository)
{
    public const string Role = "Olga.AdminProvisioner";
    public const string Permission = "ADMIN_PROVISION";

    public Task<AdminDirectoryAccount> LookupAsync(string? email, CancellationToken ct)
    {
        var normalized = email?.Trim();
        if (normalized is not { Length: > 0 and <= 254 }
            || !MailAddress.TryCreate(normalized, out var address) || address.Address != normalized)
            throw new DomainException("ADMIN_WORK_EMAIL_INVALID");
        return directory.FindCommunityAdminAsync(normalized, ct);
    }

    public async Task GrantAsync(System.Security.Claims.ClaimsPrincipal actor, AdminCommunityGrantRequest request,
        string correlationId, CancellationToken ct)
    {
        if (request.CommunityId is not { Length: > 0 and <= 64 } communityId || request.ObjectId == Guid.Empty)
            throw new DomainException("ADMIN_GRANT_INVALID");
        var actorContext = await context.RequireCommunityAsync(actor, communityId, ct);
        var tenantId = actor.FindFirst("tid")?.Value ?? throw new DomainException("ADMIN_IDENTITY_CLAIM_MISSING", 403);
        var account = await LookupAsync(request.WorkEmail, ct);
        if (account.ObjectId != request.ObjectId) throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_CHANGED", 409);
        await repository.GrantCommunityAdminAsync(tenantId, account, communityId, actorContext.ActorId, correlationId, ct);
    }
}
