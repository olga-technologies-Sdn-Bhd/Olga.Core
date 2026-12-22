using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public interface IAdminService
{
    Task<AdminPage<AdminMemberResponse>> PageMembersAsync(string communityId, string? status, string? search, string? cursor, int? limit, CancellationToken ct);
    Task<AdminPage<AdminReportResponse>> PageReportsAsync(string communityId, string? queue, string? cursor, int? limit, CancellationToken ct);
    Task<AdminPage<AdminPrivacyRequestResponse>> PagePrivacyAsync(string communityId, string? queue, string? cursor, int? limit, CancellationToken ct);
    Task<AdminPage<AdminAuditEventResponse>> PageAuditAsync(string communityId, string? actor, string? action, string? resource,
        DateOnly? from, DateOnly? to, string? cursor, int? limit, CancellationToken ct);
    Task<AdminMemberResponse> GetMemberAsync(string communityId, string memberId, CancellationToken ct);
    Task<AdminReportResponse> GetReportAsync(string communityId, string reportId, CancellationToken ct);
    Task<AdminReportResponse> UpdateReportWorkflowAsync(string communityId, string reportId, string actorId, AdminReportWorkflowRequest request, string? ifMatch, CancellationToken ct);
    Task<AdminPrivacyRequestResponse> GetPrivacyRequestAsync(string communityId, string requestId, CancellationToken ct);
    Task<AdminStatsResponse> GetStatsAsync(string communityId, CancellationToken ct);
    Task<IReadOnlyList<AdminMemberResponse>> GetMembersAsync(string communityId, string? status, string? search, CancellationToken ct);
    Task<AdminMemberResponse> SetMemberStatusAsync(string communityId, string memberId, AdminMemberStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminReportResponse>> GetReportsAsync(string communityId, string? status, CancellationToken ct);
    Task<AdminReportResponse> SetReportStatusAsync(string communityId, string reportId, AdminStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminPrivacyRequestResponse>> GetPrivacyRequestsAsync(string communityId, string? status, CancellationToken ct);
    Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<AdminAuditEventResponse>> GetAuditEventsAsync(string communityId, CancellationToken ct, string? resourceType = null, string? resourceId = null);
    Task<IReadOnlyList<AdminConsentPolicyResponse>> GetConsentPoliciesAsync(CancellationToken ct);
    Task<AdminConsentPolicyResponse> CreateConsentPolicyAsync(AdminConsentPolicyCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<AdminConsentPolicyResponse> RetireConsentPolicyAsync(string policyId, CancellationToken ct);
}

public sealed class AdminService(ICoreStore store) : IAdminService
{
    public Task<AdminPage<AdminMemberResponse>> PageMembersAsync(string communityId, string? status, string? search, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        status = string.IsNullOrEmpty(status) ? null : status;
        var term = search?.Trim().ToLowerInvariant() ?? "";
        if (status is not null && !ProfileStatuses.Contains(status)) throw new DomainException("PROFILE_STATUS_INVALID");
        if (term.Length > 200) throw new DomainException("SEARCH_INVALID");
        var scope = PageScope("members", communityId, status, term);
        var after = ParseCursor(cursor, scope);
        var size = PageSize(limit);
        var query = store.Profiles.Where(x =>
            store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId) &&
            (status == null || x.Status == status));
        if (term.Length != 0) query = query.Where(x => x.DisplayName.ToLower().Contains(term) ||
            x.MemberId.ToLower().Contains(term) || (x.Headline != null && x.Headline.ToLower().Contains(term)));
        if (after is not null) query = query.Where(x => x.CreatedAt < after.Time ||
            (x.CreatedAt == after.Time && string.Compare(x.MemberId, after.Id) < 0));
        var rows = query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.MemberId).Take(size + 1).ToArray();
        return Task.FromResult(BuildPage(rows, size, scope, x => x.CreatedAt, x => x.MemberId, Map));
    }

    public Task<AdminPage<AdminReportResponse>> PageReportsAsync(string communityId, string? queue, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (queue is not (null or "all" or "active" or "history" or "unassigned" or "escalated")) throw new DomainException("ADMIN_QUEUE_INVALID");
        var scope = PageScope("reports", communityId, queue);
        var after = ParseCursor(cursor, scope);
        var size = PageSize(limit);
        var query = store.ModerationCases.Where(x => x.CommunityId == communityId);
        if (queue is "active" or "unassigned" or "escalated") query = query.Where(x => x.Status == "OPEN" || x.Status == "TRIAGED");
        if (queue == "unassigned") query = query.Where(x => x.AssignedAdminPrincipalId == null);
        if (queue == "escalated") query = query.Where(x => x.EscalatedAt != null);
        if (queue == "history") query = query.Where(x => x.Status == "ACTIONED" || x.Status == "CLOSED");
        if (after is not null) query = query.Where(x => x.CreatedAt < after.Time ||
            (x.CreatedAt == after.Time && string.Compare(x.ModerationCaseId, after.Id) < 0));
        var rows = query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ModerationCaseId).Take(size + 1).ToArray();
        var ids = rows.Select(x => x.SubjectMemberId).OfType<string>().Distinct().ToArray();
        var names = store.Profiles.Where(x => ids.Contains(x.MemberId)).ToDictionary(x => x.MemberId, x => x.DisplayName);
        return Task.FromResult(BuildPage(rows, size, scope, x => x.CreatedAt, x => x.ModerationCaseId,
            x => Map(x, x.SubjectMemberId is null ? null : names.GetValueOrDefault(x.SubjectMemberId))));
    }

    public Task<AdminPage<AdminPrivacyRequestResponse>> PagePrivacyAsync(string communityId, string? queue, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (queue is not (null or "active" or "history" or "needs_attention")) throw new DomainException("ADMIN_QUEUE_INVALID");
        var scope = PageScope("privacy", communityId, queue);
        var after = ParseCursor(cursor, scope);
        var size = PageSize(limit);
        var query = store.PrivacyRequests.Where(x => x.CommunityId == communityId);
        if (queue == "active") query = query.Where(x => x.Status != "COMPLETED" && x.Status != "REJECTED");
        if (queue == "needs_attention") query = query.Where(x => x.Status == "PROCESSING" && x.AttentionRequiredAt != null);
        if (queue == "history") query = query.Where(x => x.Status == "COMPLETED" || x.Status == "REJECTED");
        // Active work is ordered by earliest deadline, then by stable ID.
        if (queue is "active" or "needs_attention")
        {
            var last = DateTimeOffset.MaxValue;
            if (after is not null) query = query.Where(x => (x.DueAt ?? last) > after.Time ||
                ((x.DueAt ?? last) == after.Time && string.Compare(x.PrivacyRequestId, after.Id) > 0));
            var rows = query.OrderBy(x => x.DueAt ?? last).ThenBy(x => x.PrivacyRequestId).Take(size + 1).ToArray();
            return Task.FromResult(BuildPage(rows, size, scope, x => x.DueAt ?? last, x => x.PrivacyRequestId, PrivacyReadMapper(communityId, rows)));
        }
        if (after is not null) query = query.Where(x => (x.CompletedAt ?? x.CreatedAt) < after.Time ||
            ((x.CompletedAt ?? x.CreatedAt) == after.Time && string.Compare(x.PrivacyRequestId, after.Id) < 0));
        var history = query.OrderByDescending(x => x.CompletedAt ?? x.CreatedAt).ThenByDescending(x => x.PrivacyRequestId).Take(size + 1).ToArray();
        return Task.FromResult(BuildPage(history, size, scope, x => x.CompletedAt ?? x.CreatedAt, x => x.PrivacyRequestId, PrivacyReadMapper(communityId, history)));
    }

    public Task<AdminPage<AdminAuditEventResponse>> PageAuditAsync(string communityId, string? actor, string? action, string? resource,
        DateOnly? from, DateOnly? to, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        actor = actor?.Trim().ToLowerInvariant();
        action = action?.Trim();
        resource = resource?.Trim().ToLowerInvariant();
        if (actor?.Length > 64 || action?.Length > 128 || resource?.Length > 64 || from > to)
            throw new DomainException("AUDIT_FILTER_INVALID");
        var scope = PageScope("audit", communityId, actor, action, resource,
            from?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            to?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var after = ParseCursor(cursor, scope);
        var size = PageSize(limit);
        var query = store.AuditEvents.Where(x => x.CommunityId == communityId);
        if (!string.IsNullOrEmpty(actor)) query = query.Where(x => x.ActorId != null && x.ActorId.ToLower().Contains(actor));
        if (!string.IsNullOrEmpty(action)) query = query.Where(x => x.Action == action);
        if (!string.IsNullOrEmpty(resource)) query = query.Where(x =>
            (x.ResourceId != null && x.ResourceId.ToLower().Contains(resource)) ||
            (x.ResourceType != null && x.ResourceType.ToLower().Contains(resource)));
        if (from is { } first)
        {
            var begin = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OccurredAt >= begin);
        }
        if (to is { } last && last != DateOnly.MaxValue)
        {
            var end = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OccurredAt < end);
        }
        if (after is not null)
        {
            if (!long.TryParse(after.Id, System.Globalization.CultureInfo.InvariantCulture, out var id) || id < 1)
                throw new DomainException("CURSOR_INVALID");
            query = query.Where(x => x.OccurredAt < after.Time || (x.OccurredAt == after.Time && x.AuditEventId < id));
        }
        var rows = query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.AuditEventId).Take(size + 1).ToArray();
        return Task.FromResult(BuildPage(rows, size, scope, x => x.OccurredAt,
            x => x.AuditEventId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            x => new AdminAuditEventResponse(x.AuditEventId, x.Action, x.ActorId, x.ResourceType, x.ResourceId, x.OccurredAt, x.CorrelationId)));
    }

    internal sealed record PageCursor(string Scope, DateTimeOffset Time, string Id);
    internal static int PageSize(int? limit) => Math.Clamp(limit ?? 30, 1, 100);
    internal static string PageScope(params string?[] parts) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    internal static PageCursor? ParseCursor(string? value, string scope)
    {
        if (value is null) return null;
        if (value.Length > 512) throw new DomainException("CURSOR_INVALID");
        try
        {
            var cursor = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(value));
            if (cursor?.Scope == scope && cursor.Id is { Length: > 0 and <= 64 }) return cursor;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { }
        throw new DomainException("CURSOR_INVALID");
    }

    internal static AdminPage<TResult> BuildPage<T, TResult>(T[] rows, int size, string scope,
        Func<T, DateTimeOffset> time, Func<T, string> id, Func<T, TResult> map)
    {
        var items = rows.Take(size).Select(map).ToArray();
        var cursor = rows.Length > size
            ? Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new PageCursor(scope, time(rows[size - 1]), id(rows[size - 1]))))
            : null;
        return new(items, cursor);
    }

    public Task<AdminMemberResponse> GetMemberAsync(string communityId, string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId &&
            store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId))
            ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        var verifiedProviders = store.Identities.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.VerifiedAt != null).Select(x => x.Provider).ToArray();
        return Task.FromResult(Map(profile) with { EmailVerified = verifiedProviders.Contains("EMAIL"), PhoneVerified = verifiedProviders.Contains("PHONE") });
    }

    public Task<AdminReportResponse> GetReportAsync(string communityId, string reportId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var report = store.ModerationCases.SingleOrDefault(x => x.CommunityId == communityId && x.ModerationCaseId == reportId)
            ?? throw new DomainException("REPORT_NOT_FOUND", 404);
        var name = report.SubjectMemberId is null ? null : store.Profiles
            .Where(x => x.MemberId == report.SubjectMemberId)
            .Select(x => x.DisplayName).SingleOrDefault();
        var ownerName = report.AssignedAdminPrincipalId is null ? null : store.AdminPrincipals
            .Where(x => x.AdminPrincipalId == report.AssignedAdminPrincipalId).Select(x => x.DisplayName).SingleOrDefault();
        return Task.FromResult(Map(report, name) with { AssignedAdminName = ownerName });
    }

    public async Task<AdminReportResponse> UpdateReportWorkflowAsync(string communityId, string reportId, string actorId,
        AdminReportWorkflowRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.ModerationCases.SingleOrDefault(x => x.CommunityId == communityId && x.ModerationCaseId == reportId)
            ?? throw new DomainException("REPORT_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        if (row.Status is not ("OPEN" or "TRIAGED")) throw new DomainException("REPORT_STATE_CONFLICT", 409);
        var now = DateTimeOffset.UtcNow;
        switch (request.Action)
        {
            case "CLAIM" when row.AssignedAdminPrincipalId is null || row.AssignedAdminPrincipalId == actorId:
            case "TAKE_ESCALATED" when row.EscalatedAt is not null:
                row.AssignedAdminPrincipalId = actorId;
                break;
            case "RELEASE" when row.AssignedAdminPrincipalId == actorId:
                row.AssignedAdminPrincipalId = null;
                break;
            case "ESCALATE" when row.EscalatedAt is null:
                row.EscalatedAt = now;
                break;
            default:
                throw new DomainException("REPORT_WORKFLOW_CONFLICT", 409);
        }
        row.UpdatedAt = now;
        await store.SaveAsync(ct);
        return await GetReportAsync(communityId, reportId, ct);
    }

    public Task<AdminPrivacyRequestResponse> GetPrivacyRequestAsync(string communityId, string requestId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = store.PrivacyRequests.SingleOrDefault(x => x.CommunityId == communityId && x.PrivacyRequestId == requestId)
            ?? throw new DomainException("PRIVACY_REQUEST_NOT_FOUND", 404);
        return Task.FromResult(PrivacyReadMapper(communityId, [request])(request));
    }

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
        if (row.Status != request.ProfileStatus && (row.Status, request.ProfileStatus) is not
            (("PENDING_REVIEW" or "HIDDEN", "ACTIVE") or ("ACTIVE" or "PENDING_REVIEW" or "DRAFT", "HIDDEN")))
            throw new DomainException("PROFILE_STATE_CONFLICT", 409);
        return SetMemberStatusAsync(communityId, memberId, request, ct);
    }

    public Task<AdminReportResponse> SetReportStatusAsync(string communityId, string reportId, AdminStatusRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.ModerationCases.SingleOrDefault(x => x.ModerationCaseId == reportId && x.CommunityId == communityId) ?? throw new DomainException("REPORT_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        if (row.Status != request.Status && (row.Status, request.Status) is not
            (("OPEN", "TRIAGED") or ("OPEN" or "TRIAGED", "ACTIONED" or "CLOSED")))
            throw new DomainException("REPORT_STATE_CONFLICT", 409);
        return SetReportStatusAsync(communityId, reportId, request, ct);
    }

    public Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, string? ifMatch, CancellationToken ct)
    {
        var row = store.PrivacyRequests.SingleOrDefault(x => x.PrivacyRequestId == privacyRequestId && x.CommunityId == communityId) ?? throw new DomainException("PRIVACY_REQUEST_NOT_FOUND", 404);
        RequireVersion(ifMatch, row.RowVersion);
        if (row.Status != request.Status && (row.Status, request.Status) is not
            (("OPEN", "VERIFIED") or ("VERIFIED", "PROCESSING") or ("PROCESSING", "COMPLETED") or
             ("OPEN" or "VERIFIED" or "PROCESSING", "REJECTED")))
            throw new DomainException("PRIVACY_REQUEST_STATE_CONFLICT", 409);
        if (row.Status != "COMPLETED" && request.Status == "COMPLETED" && !WithPrivacyEvidence([row])(row).CanComplete)
            throw new DomainException("PRIVACY_COMPLETION_EVIDENCE_REQUIRED", 409);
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
        var rows = store.PrivacyRequests.Where(x => x.CommunityId == communityId && (status == null || x.Status == status)).OrderBy(x => x.DueAt).Take(500).ToArray();
        IReadOnlyList<AdminPrivacyRequestResponse> result = rows.Select(PrivacyReadMapper(communityId, rows)).ToArray();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<AdminAuditEventResponse>> GetAuditEventsAsync(string communityId, CancellationToken ct, string? resourceType = null, string? resourceId = null)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<AdminAuditEventResponse> result = store.AuditEvents
            .Where(value => value.CommunityId == communityId
                && (resourceType == null || value.ResourceType == resourceType)
                && (resourceId == null || value.ResourceId == resourceId))
            .OrderByDescending(value => value.OccurredAt)
            .ThenByDescending(value => value.AuditEventId)
            .Take(200)
            .Select(value => new AdminAuditEventResponse(value.AuditEventId, value.Action, value.ActorId, value.ResourceType, value.ResourceId, value.OccurredAt, value.CorrelationId))
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task<AdminPrivacyRequestResponse> SetPrivacyRequestStatusAsync(string communityId, string privacyRequestId, AdminStatusRequest request, CancellationToken ct)
    {
        if (!PrivacyStatuses.Contains(request.Status)) throw new DomainException("PRIVACY_REQUEST_STATUS_INVALID");
        var row = store.PrivacyRequests.SingleOrDefault(x => x.PrivacyRequestId == privacyRequestId && x.CommunityId == communityId) ?? throw new DomainException("PRIVACY_REQUEST_NOT_FOUND", 404);
        if (row.Status is "COMPLETED" or "REJECTED" && row.Status != request.Status) throw new DomainException("PRIVACY_REQUEST_CLOSED", 409);
        if (row.RequestType == "DELETE" && row.Status == "PROCESSING" && request.Status == "REJECTED")
            throw new DomainException("PRIVACY_DELETION_ALREADY_STARTED", 409);
        if (row.RequestType == "DELETE" && row.Status == "PROCESSING" && request.Status is not ("PROCESSING" or "COMPLETED"))
            throw new DomainException("PRIVACY_REQUEST_STATE_CONFLICT", 409);
        if (row.RequestType == "DELETE" && row.Status != "COMPLETED" && request.Status == "COMPLETED" &&
            !WithPrivacyEvidence([row])(row).CanComplete)
            throw new DomainException("PRIVACY_COMPLETION_EVIDENCE_REQUIRED", 409);
        var now = DateTimeOffset.UtcNow;
        row.Status = row.RequestType == "DELETE" && request.Status == "VERIFIED" ? "PROCESSING" : request.Status;
        if (request.Status is "VERIFIED" or "PROCESSING" or "COMPLETED") row.VerifiedAt ??= now;
        if (request.Status is "COMPLETED" or "REJECTED") row.CompletedAt ??= now;
        row.UpdatedAt = now;
        // Rejection is allowed before processing; the worker erases data before completion.
        if (row.RequestType == "DELETE" && request.Status == "REJECTED" &&
            !store.PrivacyRequests.Any(x => x.MemberId == row.MemberId && x.RequestType == "DELETE" && x.PrivacyRequestId != row.PrivacyRequestId && (x.Status == "OPEN" || x.Status == "VERIFIED" || x.Status == "PROCESSING")))
        {
            var account = store.Accounts.SingleOrDefault(x => x.MemberId == row.MemberId);
            if (account is not null) account.DeletedAt = null;
        }
        AddChange(communityId, row.MemberId, "PRIVACY_REQUEST", row.PrivacyRequestId, new { row.PrivacyRequestId, row.RequestType, row.Status, row.CreatedAt, row.DueAt });
        await store.SaveAsync(ct);
        return PrivacyReadMapper(communityId, [row])(row);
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

    private static AdminMemberResponse Map(MemberProfile x)
    {
        var details = x.ProfessionalDetailsJson is null ? null : JsonSerializer.Deserialize<ProfessionalDetails>(x.ProfessionalDetailsJson, JsonOptions);
        var count = x.OfferingsJson is null ? (int?)null : JsonSerializer.Deserialize<ProfileOffering[]>(x.OfferingsJson, JsonOptions)?.Length;
        return new(x.MemberId, x.DisplayName, x.Headline, x.Sector, x.Status, x.Visibility, x.CompletenessScore, x.CreatedAt, x.UpdatedAt, $"\"{x.Version}\"",
            details?.Organization, details?.Industry, details?.City, count, count.HasValue ? count.Value > 0 : null);
    }
    private static AdminReportResponse Map(ModerationCase x, string? subjectName) => new(x.ModerationCaseId, x.SourceType, x.SubjectMemberId, subjectName, x.ResourceType, x.ResourceId, x.Priority, x.Status, x.CreatedAt, x.ClosedAt, $"\"{x.RowVersion}\"", x.AssignedAdminPrincipalId, x.EscalatedAt);
    private static AdminPrivacyRequestResponse Map(PrivacyRequest x) => new(x.PrivacyRequestId, x.MemberId, x.RequestType, x.Status, x.CreatedAt, x.DueAt, x.VerifiedAt, x.CompletedAt, $"\"{x.RowVersion}\"");

    private Func<PrivacyRequest, AdminPrivacyRequestResponse> PrivacyReadMapper(string communityId, PrivacyRequest[] rows)
    {
        var mapEvidence = WithPrivacyEvidence(rows);
        if (rows.Length == 0) return mapEvidence;
        var memberIds = rows.Select(x => x.MemberId).Distinct().ToArray();
        var names = store.Profiles.Where(x => memberIds.Contains(x.MemberId) &&
                store.Accounts.Any(a => a.MemberId == x.MemberId && a.CommunityId == communityId))
            .Select(x => new { x.MemberId, x.DisplayName })
            .ToDictionary(x => x.MemberId, x => x.DisplayName);
        return row =>
        {
            var name = names.GetValueOrDefault(row.MemberId)?.Trim();
            return mapEvidence(row) with { MemberDisplayName = string.IsNullOrEmpty(name) ? null : name };
        };
    }

    private Func<PrivacyRequest, AdminPrivacyRequestResponse> WithPrivacyEvidence(IEnumerable<PrivacyRequest> rows)
    {
        var ids = rows.Select(x => x.PrivacyRequestId).ToArray();
        if (ids.Length == 0) return Map;
        var tasks = store.PrivacyTasks.Where(x => ids.Contains(x.PrivacyRequestId)).ToArray().ToLookup(x => x.PrivacyRequestId);
        return row =>
        {
            var evidence = tasks[row.PrivacyRequestId].ToArray();
            var complete = evidence.Length > 0 && evidence.All(x => x.Status is ("COMPLETED" or "EXEMPTED") &&
                x.CompletedAt != null && !string.IsNullOrWhiteSpace(x.EvidenceCode));
            if (row.RequestType == "DELETE") complete &= PrivacyDeletionEvidence.IsComplete(evidence);
            return Map(row) with
            {
                CanComplete = complete && row.Status == "PROCESSING" && row.RequestType != "EXPORT",
                NeedsAttention = row.Status == "PROCESSING" && row.AttentionRequiredAt != null,
                AttentionRequiredAt = row.AttentionRequiredAt,
                DisplayStatus = row.RequestType == "DELETE" ? row.Status switch
                {
                    "PROCESSING" when row.AttentionRequiredAt != null => "Needs attention",
                    "PROCESSING" or "VERIFIED" => "Deleting data", "COMPLETED" => "Deleted",
                    "OPEN" => "Identity verification needed", _ => row.Status
                } : null,
                Tasks = evidence.OrderBy(x => x.DomainCode).ThenBy(x => x.ActionType)
                    .Select(x => new AdminPrivacyTaskResponse(x.DomainCode, x.ActionType, x.Status, x.AttemptCount,
                        x.EvidenceCode, x.LastErrorCode, x.CompletedAt, x.NextAttemptAt)).ToArray(),
                ExportGeneratedAt = row.RequestType == "EXPORT" && row.Status == "COMPLETED" && complete &&
                    evidence.All(x => x.EvidenceCode == "CORE_SELF_SERVICE_EXPORT") ? row.CompletedAt : null
            };
        };
    }
}
