using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminService
{
    Task<AdminStatsResponse> GetStatsAsync(string communityId, CancellationToken ct);
    Task<IReadOnlyList<AdminMemberResponse>> GetMembersAsync(string communityId, string? status, string? search, CancellationToken ct);
    Task<AdminMemberResponse> SetMemberStatusAsync(string communityId, string memberId, AdminMemberStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminReportResponse>> GetReportsAsync(string communityId, string? status, CancellationToken ct);
    Task<AdminReportResponse> SetReportStatusAsync(string communityId, string reportId, AdminStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminPrivacyRequestResponse>> GetPrivacyRequestsAsync(string communityId, string? status, CancellationToken ct);
    Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminAuditEventResponse>> GetAuditEventsAsync(string communityId, CancellationToken ct);
    Task<IReadOnlyList<AdminConsentPolicyResponse>> GetConsentPoliciesAsync(CancellationToken ct);
    Task<AdminConsentPolicyResponse> CreateConsentPolicyAsync(AdminConsentPolicyCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<AdminConsentPolicyResponse> RetireConsentPolicyAsync(string policyId, CancellationToken ct);
}

public sealed class AdminService(ICoreStore store) : IAdminService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    // Allowed values mirror the DB check constraints.
    private static readonly string[] ProfileStatuses = ["DRAFT", "PENDING_REVIEW", "ACTIVE", "HIDDEN"];
    private static readonly string[] ReportStatuses = ["OPEN", "TRIAGED", "ACTIONED", "CLOSED"];
    private static readonly string[] PrivacyStatuses = ["OPEN", "VERIFIED", "PROCESSING", "COMPLETED", "REJECTED"];

    // Test/in-process compatibility only. HTTP admin routes always supply an authorized community.
    public Task<AdminStatsResponse> GetStatsAsync(CancellationToken ct) => GetStatsAsync("olga", ct);
    public Task<IReadOnlyList<AdminMemberResponse>> GetMembersAsync(string? status, string? search, CancellationToken ct) => GetMembersAsync("olga", status, search, ct);
    public Task<AdminMemberResponse> SetMemberStatusAsync(string memberId, AdminMemberStatusRequest request, CancellationToken ct) => SetMemberStatusAsync("olga", memberId, request, ct);
    public Task<IReadOnlyList<AdminReportResponse>> GetReportsAsync(string? status, CancellationToken ct) => GetReportsAsync("olga", status, ct);
    public Task<AdminReportResponse> SetReportStatusAsync(string reportId, AdminStatusRequest request, CancellationToken ct) => SetReportStatusAsync("olga", reportId, request, ct);
    public Task<IReadOnlyList<AdminPrivacyRequestResponse>> GetPrivacyRequestsAsync(string? status, CancellationToken ct) => GetPrivacyRequestsAsync("olga", status, ct);
    public Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string privacyRequestId, AdminStatusRequest request, CancellationToken ct) => SetPrivacyRequestStatusAsync("olga", privacyRequestId, request, ct);

    public Task<AdminMemberResponse> SetMemberStatusAsync(string communityId, string memberId, AdminMemberStatusRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.Profiles.SingleOrDefault(x => x.MemberId == memberId && store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId)) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.Version);
        return SetMemberStatusAsync(communityId, memberId, request, ct);
    }

    public Task<AdminReportResponse> SetReportStatusAsync(string communityId, string reportId, AdminStatusRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.ModerationCases.SingleOrDefault(x => x.ModerationCaseId == reportId && x.CommunityId == communityId) ?? throw new DomainException("REPORT_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        return SetReportStatusAsync(communityId, reportId, request, ct);
    }

    public Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.PrivacyRequests.SingleOrDefault(x => x.PrivacyRequestId == privacyRequestId && x.CommunityId == communityId) ?? throw new DomainException("PRIVACY_REQUEST_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        return SetPrivacyRequestStatusAsync(communityId, privacyRequestId, request, ct);
    }

    public Task<AdminStatsResponse> GetStatsAsync(string communityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var weekAgo = now.AddDays(-7);
        return Task.FromResult(new AdminStatsResponse(
            store.Profiles.Count(x => store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId)),
            store.Profiles.Count(x => x.Status == "ACTIVE" && store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId)),
            store.Events.Count(x => x.CommunityId == communityId && x.Status == "PUBLISHED" && x.StartsAt > now),
            store.ModerationCases.Count(x => x.CommunityId == communityId && (x.Status == "OPEN" || x.Status == "TRIAGED")),
            store.PrivacyRequests.Count(x => x.CommunityId == communityId && x.Status != "COMPLETED" && x.Status != "REJECTED"),
            store.Connections.Count(x => x.ConnectedAt >= weekAgo && store.Accounts.Any(a => a.MemberId == x.MemberLowId && a.CommunityId == communityId))));
    }

    public Task<IReadOnlyList<AdminMemberResponse>> GetMembersAsync(string communityId, string? status, string? search, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (status is not null && !ProfileStatuses.Contains(status)) throw new DomainException("PROFILE_STATUS_INVALID");
        var query = store.Profiles.Where(x => store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId) && (status == null || x.Status == status));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(x => x.MemberId.ToLower().Contains(term) || x.DisplayName.ToLower().Contains(term));
        }
        IReadOnlyList<AdminMemberResponse> result = query.OrderByDescending(x => x.CreatedAt).Take(500).AsEnumerable().Select(Map).ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminMemberResponse> SetMemberStatusAsync(string communityId, string memberId, AdminMemberStatusRequest request, CancellationToken ct)
    {
        if (!ProfileStatuses.Contains(request.ProfileStatus)) throw new DomainException("PROFILE_STATUS_INVALID");
        var row = store.Profiles.SingleOrDefault(x => x.MemberId == memberId && store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId)) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        var now = DateTimeOffset.UtcNow;
        row.Status = request.ProfileStatus;
        row.UpdatedAt = now;
        if (row.Status == "ACTIVE") row.PublishedAt ??= now;
        // A member taken out of ACTIVE must not stay visible in any live event.
        if (row.Status != "ACTIVE")
            foreach (var session in store.LiveSessions.Where(x => x.MemberId == memberId && x.Status == "ACTIVE").ToArray())
            {
                session.Status = "DISABLED";
                session.RevokedAt = now;
                session.UpdatedAt = now;
            }
        AddChange(communityId, memberId, "PROFILE", memberId, new { member_id = memberId, profile_status = row.Status, row.UpdatedAt });
        await store.SaveAsync(ct);
        return Map(row);
    }

    public Task<IReadOnlyList<AdminReportResponse>> GetReportsAsync(string communityId, string? status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (status is not null && !ReportStatuses.Contains(status)) throw new DomainException("REPORT_STATUS_INVALID");
        var cases = store.ModerationCases.Where(x => x.CommunityId == communityId && (status == null || x.Status == status)).OrderByDescending(x => x.CreatedAt).Take(500).ToArray();
        var subjectIds = cases.Where(x => x.SubjectMemberId != null).Select(x => x.SubjectMemberId!).Distinct().ToArray();
        var names = store.Profiles.Where(x => subjectIds.Contains(x.MemberId)).ToDictionary(x => x.MemberId, x => x.DisplayName);
        IReadOnlyList<AdminReportResponse> result = cases.Select(x => Map(x, x.SubjectMemberId is null ? null : names.GetValueOrDefault(x.SubjectMemberId))).ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminReportResponse> SetReportStatusAsync(string communityId, string reportId, AdminStatusRequest request, CancellationToken ct)
    {
        if (!ReportStatuses.Contains(request.Status)) throw new DomainException("REPORT_STATUS_INVALID");
        var row = store.ModerationCases.SingleOrDefault(x => x.ModerationCaseId == reportId && x.CommunityId == communityId) ?? throw new DomainException("REPORT_NOT_FOUND", 404);
        var now = DateTimeOffset.UtcNow;
        row.Status = request.Status;
        row.ClosedAt = request.Status is "ACTIONED" or "CLOSED" ? row.ClosedAt ?? now : null;
        row.UpdatedAt = now;
        await store.SaveAsync(ct);
        var name = row.SubjectMemberId is null ? null : store.Profiles.Where(x => x.MemberId == row.SubjectMemberId).Select(x => x.DisplayName).FirstOrDefault();
        return Map(row, name);
    }

    public Task<IReadOnlyList<AdminPrivacyRequestResponse>> GetPrivacyRequestsAsync(string communityId, string? status, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (status is not null && !PrivacyStatuses.Contains(status)) throw new DomainException("PRIVACY_REQUEST_STATUS_INVALID");
        IReadOnlyList<AdminPrivacyRequestResponse> result = store.PrivacyRequests.Where(x => x.CommunityId == communityId && (status == null || x.Status == status)).OrderBy(x => x.DueAt).Take(500).AsEnumerable().Select(Map).ToArray();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<AdminAuditEventResponse>> GetAuditEventsAsync(string communityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<AdminAuditEventResponse> result = store.AuditEvents
            .Where(value => value.CommunityId == communityId)
            .OrderByDescending(value => value.OccurredAt)
            .Take(200)
            .Select(value => new AdminAuditEventResponse(value.AuditEventId, value.Action, value.ActorId, value.ResourceType, value.ResourceId, value.OccurredAt))
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, CancellationToken ct)
    {
        if (!PrivacyStatuses.Contains(request.Status)) throw new DomainException("PRIVACY_REQUEST_STATUS_INVALID");
        var row = store.PrivacyRequests.SingleOrDefault(x => x.PrivacyRequestId == privacyRequestId && x.CommunityId == communityId) ?? throw new DomainException("PRIVACY_REQUEST_NOT_FOUND", 404);
        if (row.Status is "COMPLETED" or "REJECTED" && row.Status != request.Status) throw new DomainException("PRIVACY_REQUEST_CLOSED", 409);
        var now = DateTimeOffset.UtcNow;
        row.Status = request.Status;
        if (request.Status is "VERIFIED" or "PROCESSING" or "COMPLETED") row.VerifiedAt ??= now;
        if (request.Status is "COMPLETED" or "REJECTED") row.CompletedAt ??= now;
        row.UpdatedAt = now;
        // Rejecting a deletion request restores the member; completing one keeps deleted_at for the erase step.
        if (row.RequestType == "DELETE" && request.Status == "REJECTED" &&
            !store.PrivacyRequests.Any(x => x.MemberId == row.MemberId && x.RequestType == "DELETE" && x.PrivacyRequestId != row.PrivacyRequestId && (x.Status == "OPEN" || x.Status == "VERIFIED" || x.Status == "PROCESSING")))
        {
            var account = store.Accounts.SingleOrDefault(x => x.MemberId == row.MemberId);
            if (account is not null) account.DeletedAt = null;
        }
        AddChange(communityId, row.MemberId, "PRIVACY_REQUEST", row.PrivacyRequestId, new { row.PrivacyRequestId, row.RequestType, row.Status, row.CreatedAt, row.DueAt });
        await store.SaveAsync(ct);
        return Map(row);
    }

    public Task<IReadOnlyList<AdminConsentPolicyResponse>> GetConsentPoliciesAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        IReadOnlyList<AdminConsentPolicyResponse> result = store.ConsentPolicies.OrderBy(x => x.PurposeCode).ThenByDescending(x => x.EffectiveFrom).AsEnumerable().Select(x => Map(x, now)).ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminConsentPolicyResponse> CreateConsentPolicyAsync(AdminConsentPolicyCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        var purpose = request.PurposeCode?.Trim().ToUpperInvariant() ?? "";
        if (purpose.Length is 0 or > 64 || !purpose.All(ch => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch == '_')) throw new DomainException("CONSENT_POLICY_INVALID");
        var version = request.Version?.Trim() ?? "";
        var locale = string.IsNullOrWhiteSpace(request.Locale) ? "en" : request.Locale.Trim();
        if (version.Length is 0 or > 32 || locale.Length > 16) throw new DomainException("CONSENT_POLICY_INVALID");
        if (request.ContentHash is not null && (request.ContentHash.Length != 64 || !request.ContentHash.All(char.IsAsciiHexDigit))) throw new DomainException("CONSENT_POLICY_INVALID");

        // Policy ID derives from the idempotency key, so a retried create returns the original policy.
        var policyId = $"cpol_{Hash("consent.policy.create", idempotencyKey)[..32]}";
        var existing = store.ConsentPolicies.SingleOrDefault(x => x.PolicyId == policyId);
        if (existing is not null) return Map(existing, DateTimeOffset.UtcNow);
        // Mirrors ux_consent_policy_purpose_version_locale.
        if (store.ConsentPolicies.Any(x => x.PurposeCode == purpose && x.Version == version && x.Locale == locale)) throw new DomainException("CONSENT_POLICY_EXISTS", 409);

        var row = new ConsentPolicy
        {
            PolicyId = policyId,
            PurposeCode = purpose,
            Version = version,
            Locale = locale,
            // content_hash records what the member was shown; derived from the text when only that is supplied.
            ContentHash = request.ContentHash?.ToLowerInvariant() ?? Hash(request.Text ?? $"{purpose}\n{version}\n{locale}"),
            EffectiveFrom = request.EffectiveFrom ?? DateTimeOffset.UtcNow
        };
        store.Add(row);
        await store.SaveAsync(ct);
        return Map(row, DateTimeOffset.UtcNow);
    }

    public async Task<AdminConsentPolicyResponse> RetireConsentPolicyAsync(string policyId, CancellationToken ct)
    {
        var row = store.ConsentPolicies.SingleOrDefault(x => x.PolicyId == policyId) ?? throw new DomainException("CONSENT_POLICY_NOT_FOUND", 404);
        var now = DateTimeOffset.UtcNow;
        if (row.RetiredAt is null)
        {
            row.RetiredAt = now;
            row.UpdatedAt = now;
            await store.SaveAsync(ct);
        }
        return Map(row, now);
    }

    private static string Hash(params string[] values) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', values)))).ToLowerInvariant();
    private static void RequireVersion(string? ifMatch, long version)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (!string.Equals(ifMatch, $"\"{version}\"", StringComparison.Ordinal)) throw new DomainException("RESOURCE_VERSION_CONFLICT", 412);
    }
    private static AdminConsentPolicyResponse Map(ConsentPolicy x, DateTimeOffset now) => new(x.PolicyId, x.PurposeCode, x.Version, x.Locale, x.ContentHash, x.EffectiveFrom, x.RetiredAt,
        x.RetiredAt is not null && x.RetiredAt <= now ? "RETIRED" : x.EffectiveFrom > now ? "SCHEDULED" : "ACTIVE");

    private void AddChange(string communityId, string memberId, string type, string id, object payload) => store.Add(new SyncChange { CommunityId = communityId, MemberScopeId = memberId, ResourceType = type, ResourceId = id, ChangeType = "UPSERT", PayloadJson = JsonSerializer.Serialize(payload, JsonOptions) });

    private static AdminMemberResponse Map(MemberProfile x) => new(x.MemberId, x.DisplayName, x.Headline, x.Sector, x.Status, x.Visibility, x.CompletenessScore, x.CreatedAt, x.UpdatedAt, $"\"{x.Version}\"");
    private static AdminReportResponse Map(ModerationCase x, string? subjectName) => new(x.ModerationCaseId, x.SourceType, x.SubjectMemberId, subjectName, x.ResourceType, x.ResourceId, x.Priority, x.Status, x.CreatedAt, x.ClosedAt, $"\"{x.RowVersion}\"");
    private static AdminPrivacyRequestResponse Map(PrivacyRequest x) => new(x.PrivacyRequestId, x.MemberId, x.RequestType, x.Status, x.CreatedAt, x.DueAt, x.VerifiedAt, x.CompletedAt, $"\"{x.RowVersion}\"");
}
