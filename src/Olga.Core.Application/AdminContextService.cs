using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminContextService
{
    string ResolveActorId(ClaimsPrincipal user);
    Task<AdminContextResponse> ResolveAsync(ClaimsPrincipal user, CancellationToken ct);
    Task<AdminContextResponse> RequireCommunityAsync(ClaimsPrincipal user, string communityId, CancellationToken ct);
    EventStaffContext RequireEventStaff(ClaimsPrincipal user, string eventId, string permission, CancellationToken ct);
}

public sealed record EventStaffContext(string ActorId, string CommunityId);

public sealed class AdminContextService(ICoreStore store) : IAdminContextService
{
    public const string EventStaffRole = "Olga.EventStaff";
    public const string EventReportRead = "EVENT_REPORT_READ";
    public const string EventCheckIn = "EVENT_CHECK_IN";

    private static readonly string[] CommunityPermissions =
    [
        "COMMUNITY_READ", "STATS_READ", "EVENT_READ", "EVENT_MANAGE", "MEMBER_READ", "MEMBER_MANAGE",
        "VENUE_READ", "VENUE_MANAGE", "MODERATION_READ", "MODERATION_MANAGE", "PRIVACY_READ", "PRIVACY_MANAGE", "AUDIT_READ"
    ];

    public Task<AdminContextResponse> ResolveAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var principal = ResolvePrincipal(user);

        var tokenRoles = user.FindAll("roles").Select(value => value.Value)
            .Concat(user.FindAll(ClaimTypes.Role).Select(value => value.Value))
            .Where(value => value is "Olga.PlatformAdmin" or "Olga.CommunityAdmin")
            .Distinct(StringComparer.Ordinal).ToArray();
        if (tokenRoles.Length == 0) throw new DomainException("ADMIN_ROLE_REQUIRED", 403);

        var platformAdmin = tokenRoles.Contains("Olga.PlatformAdmin", StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var allowedIds = platformAdmin
            ? store.Communities.Where(value => value.Status == "ACTIVE").Select(value => value.CommunityId)
            : store.AdminCommunityAccess.Where(value => value.AdminPrincipalId == principal.AdminPrincipalId
                && value.RoleCode == "Olga.CommunityAdmin" && value.Status == "ACTIVE" && value.RevokedAt == null
                && (value.ExpiresAt == null || value.ExpiresAt > now)).Select(value => value.CommunityId);
        var communities = store.Communities.Where(value => allowedIds.Contains(value.CommunityId) && value.Status == "ACTIVE")
            .OrderBy(value => value.Name)
            .Select(value => new { value.CommunityId, value.Name, value.Status, value.DefaultLocale, value.RowVersion })
            .AsEnumerable()
            .Select(value => new AdminCommunityResponse(value.CommunityId, value.Name, value.Status, value.DefaultLocale, FormattableString.Invariant($"\"{value.RowVersion}\""))).ToArray();
        var permissions = platformAdmin
            ? CommunityPermissions.Concat(["COMMUNITY_SWITCH", "SCI_ADMIN"]).ToArray()
            : CommunityPermissions;

        return Task.FromResult(new AdminContextResponse(principal.AdminPrincipalId, principal.DisplayName, platformAdmin, tokenRoles, permissions, communities));
    }

    public async Task<AdminContextResponse> RequireCommunityAsync(ClaimsPrincipal user, string communityId, CancellationToken ct)
    {
        var context = await ResolveAsync(user, ct);
        if (!context.Communities.Any(value => value.CommunityId == communityId))
            throw new DomainException("COMMUNITY_NOT_FOUND", 404);
        return context;
    }

    public EventStaffContext RequireEventStaff(ClaimsPrincipal user, string eventId, string permission, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!user.FindAll("roles").Any(claim => claim.Value == EventStaffRole))
            throw new DomainException("ADMIN_ROLE_REQUIRED", 403);

        var principal = ResolvePrincipal(user);
        var now = DateTimeOffset.UtcNow;
        var communityId = (from grant in store.AdminEventAccess
                           join evt in store.Events on grant.EventId equals evt.EventId
                           join community in store.Communities on evt.CommunityId equals community.CommunityId
                           where grant.AdminPrincipalId == principal.AdminPrincipalId && grant.EventId == eventId
                               && grant.PermissionCode == permission && grant.RevokedAt == null
                               && grant.GrantedAt <= now && grant.ExpiresAt > now && community.Status == "ACTIVE"
                           select evt.CommunityId).SingleOrDefault();
        return communityId is null
            ? throw new DomainException("EVENT_NOT_FOUND", 404)
            : new EventStaffContext(principal.AdminPrincipalId, communityId);
    }

    public string ResolveActorId(ClaimsPrincipal user) => ResolvePrincipal(user).AdminPrincipalId;

    private AdminPrincipal ResolvePrincipal(ClaimsPrincipal user)
    {
        var tenant = RequiredClaim(user, "tid");
        var subject = user.FindFirst("oid")?.Value ?? user.FindFirst("sub")?.Value ?? throw new DomainException("ADMIN_IDENTITY_CLAIM_MISSING", 403);
        var subjectHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject))).ToLowerInvariant();
        return store.AdminPrincipals.SingleOrDefault(value =>
            value.IdentityProvider == "ENTRA" && value.ProviderTenantId == tenant && value.ProviderSubjectHash == subjectHash && value.Status == "ACTIVE")
            ?? throw new DomainException("ADMIN_PRINCIPAL_NOT_FOUND", 403);
    }

    private static string RequiredClaim(ClaimsPrincipal user, string type) =>
        user.FindFirst(type)?.Value ?? throw new DomainException("ADMIN_IDENTITY_CLAIM_MISSING", 403);
}
