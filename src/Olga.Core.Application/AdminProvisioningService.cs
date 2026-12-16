using System.Net.Mail;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record AdminDirectoryAccount(Guid ObjectId, string DisplayName, string WorkEmail);
public sealed record AdminDirectoryLookupRequest(string? WorkEmail);
public sealed record AdminCommunityGrantRequest(string? WorkEmail, Guid ObjectId, string? CommunityId);
public sealed record AdminCommunityGrantResponse(string AdminPrincipalId, string DisplayName, DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt, string ETag);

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
    IAdminProvisioningRepository repository, ICoreStore store)
{
    public const string Role = "Olga.AdminProvisioner";
    public const string Permission = "ADMIN_PROVISION";

    public async Task<IReadOnlyList<AdminCommunityGrantResponse>> ListAsync(System.Security.Claims.ClaimsPrincipal user, string communityId, CancellationToken ct)
    {
        await context.RequireCommunityAsync(user, communityId, ct);
        var query = from grant in Active(communityId, DateTimeOffset.UtcNow)
                    join principal in store.AdminPrincipals on grant.AdminPrincipalId equals principal.AdminPrincipalId
                    orderby principal.DisplayName, grant.AdminPrincipalId
                    select new { Grant = grant, principal.DisplayName };
        return query.AsEnumerable().Select(x => Map(x.Grant, x.DisplayName)).ToArray();
    }

    public async Task<AdminCommunityGrantResponse> RevokeAsync(System.Security.Claims.ClaimsPrincipal user, string communityId, string principalId, string? ifMatch, CancellationToken ct)
    {
        var actor = await context.RequireCommunityAsync(user, communityId, ct);
        if (actor.ActorId == principalId) throw new DomainException("ADMIN_SELF_REVOCATION_NOT_ALLOWED", 409);
        var now = DateTimeOffset.UtcNow;
        var grant = Active(communityId, now).SingleOrDefault(x => x.AdminPrincipalId == principalId)
            ?? throw new DomainException("ADMIN_GRANT_NOT_FOUND", 404);
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (Version(grant) != ifMatch) throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
        var name = store.AdminPrincipals.Where(x => x.AdminPrincipalId == principalId).Select(x => x.DisplayName).Single();
        grant.Status = "REVOKED";
        grant.RevokedAt = now;
        await store.SaveAsync(ct);
        return Map(grant, name);
    }

    private IQueryable<AdminCommunityAccess> Active(string communityId, DateTimeOffset now) =>
        store.AdminCommunityAccess.Where(x => x.CommunityId == communityId && x.RoleCode == "Olga.CommunityAdmin" &&
            x.Status == "ACTIVE" && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now));

    // Include the grant generation so a stale ETag cannot revoke a replacement grant.
    private static string Version(AdminCommunityAccess grant) => FormattableString.Invariant($"\"{grant.AdminCommunityAccessId}-{grant.RowVersion}\"");

    private static AdminCommunityGrantResponse Map(AdminCommunityAccess grant, string displayName) =>
        new(grant.AdminPrincipalId, displayName, grant.GrantedAt, grant.ExpiresAt, Version(grant));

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
