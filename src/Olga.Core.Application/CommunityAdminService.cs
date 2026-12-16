using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface ICommunityAdminRepository
{
    Task<Community> CreateAsync(Community community, string actorId, string key, string requestHash,
        string correlationId, CancellationToken ct);
    Task<Community> UpdateAsync(string communityId, string name, string locale, string? ifMatch, CancellationToken ct);
}

public sealed class CommunityAdminService(IAdminContextService context, ICommunityAdminRepository repository)
{
    public async Task<Community> UpdateAsync(ClaimsPrincipal user, string communityId, AdminCommunityUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        var actor = await context.RequireCommunityAsync(user, communityId, ct);
        if (!actor.IsPlatformAdmin) throw new DomainException("ADMIN_PLATFORM_ROLE_REQUIRED", 403);
        var (name, locale) = ValidateSettings(request.Name, request.DefaultLocale);
        return await repository.UpdateAsync(communityId, name, locale, ifMatch, ct);
    }

    public async Task<Community> CreateAsync(ClaimsPrincipal user, AdminCommunityCreateRequest request, string key,
        string correlationId, CancellationToken ct)
    {
        var actor = await context.ResolveAsync(user, ct);
        if (!actor.IsPlatformAdmin) throw new DomainException("ADMIN_PLATFORM_ROLE_REQUIRED", 403);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");

        if (request.CommunityId is not { Length: > 0 and <= 64 } id
            || !Regex.IsMatch(id, @"\A[a-z0-9]+(?:[_-][a-z0-9]+)*\z", RegexOptions.CultureInvariant))
            throw new DomainException("COMMUNITY_ID_INVALID");
        var (name, locale) = ValidateSettings(request.Name, request.DefaultLocale);
        var requestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { id, name, locale })));
        var community = new Community { CommunityId = id, Name = name, DefaultLocale = locale, Status = "ACTIVE" };
        return await repository.CreateAsync(community, actor.ActorId, key, requestHash, correlationId, ct);
    }

    private static (string Name, string Locale) ValidateSettings(string? requestedName, string? requestedLocale)
    {
        var trimmedName = requestedName?.Trim();
        if (trimmedName is not { Length: > 0 and <= 200 } name || name.Any(char.IsControl))
            throw new DomainException("COMMUNITY_NAME_INVALID");
        if (requestedLocale is not { Length: > 0 and <= 16 } locale
            || !Regex.IsMatch(locale, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*\z", RegexOptions.CultureInvariant))
            throw new DomainException("COMMUNITY_LOCALE_INVALID");

        return (name, locale);
    }
}
