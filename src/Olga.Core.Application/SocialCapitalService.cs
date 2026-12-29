using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record ProtectedContactImport(
    string ContactRecordId,
    string LinkId,
    byte[] LabelCiphertext,
    string? EmailHash,
    string? PhoneHash,
    byte[]? JobTitleCiphertext,
    byte[]? CompanyCiphertext,
    byte[]? IndustryCiphertext,
    byte[]? CityCiphertext);

public sealed record ContactIdentityHash(string Ref, string IdentifierType, string Hash);

public interface IExportContactRepository
{
    Task<IReadOnlyList<ExportContact>> GetExportContactsAsync(string ownerMemberId, CancellationToken ct);
}

public interface ISocialCapitalRepository : IExportContactRepository
{
    Task<VentureResponse> CreateVentureAsync(string ownerMemberId, VentureCreateRequest request, CancellationToken ct);
    Task<IReadOnlyList<VentureResponse>> ListVenturesAsync(string ownerMemberId, CancellationToken ct);
    Task<VentureResponse?> GetVentureAsync(string ownerMemberId, string ventureId, CancellationToken ct);
    Task<ContactImportResponse> ImportContactsAsync(string ownerMemberId, IReadOnlyList<ProtectedContactImport> contacts, int retentionDays, CancellationToken ct);
    Task<ContactMatchListResponse> MatchContactsAsync(string memberId, IReadOnlyList<ContactIdentityHash> identities, CancellationToken ct);
    Task<InviteBatchResponse> CreateInviteBatchAsync(string ownerMemberId, InviteBatchCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<InvitationAcceptResponse> AcceptInvitationAsync(string recipientMemberId, string token, string idempotencyKey, CancellationToken ct);
    Task<SciContactPage> GetSciAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct, string? band = null, string? contactMemberId = null, string? linkId = null);
    Task<SciSummaryResponse> GetSciSummaryAsync(string ownerMemberId, CancellationToken ct);
    Task<IReadOnlyList<SciHistoryPoint>> GetSciHistoryAsync(string ownerMemberId, DateOnly from, CancellationToken ct);
    Task<SciReachOutPage> GetReachOutAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct);
    Task<RelationshipOutcomeResponse> CreateOutcomeAsync(string memberId, RelationshipOutcomeCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<RelationshipOutcomeResponse> DecideOutcomeAsync(string memberId, string outcomeId, RelationshipOutcomeDecisionRequest request, string idempotencyKey, CancellationToken ct);
    Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId, bool pendingOnly, string? cursor, int limit, CancellationToken ct);
    Task<RelationshipInteractionResponse?> GetMeetingAsync(string memberId, string commitId, CancellationToken ct);
    Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId, MeetingResponseRequest request, string idempotencyKey, CancellationToken ct);
    Task<ImportedContactPage> ListContactsAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct);
    Task<InviteBatchDetailResponse?> GetInviteBatchAsync(string ownerMemberId, string batchId, CancellationToken ct);
    Task<InvitationDispatch> ResendInvitationAsync(string ownerMemberId, string invitationId, int expiresInDays, string idempotencyKey, CancellationToken ct);
    Task<InvitationPreviewResponse> OpenInvitationAsync(string viewerMemberId, string token, CancellationToken ct);
    Task<PendingInvitationPage> ListPendingInvitationsAsync(string memberId, string? cursor, int limit, CancellationToken ct);
    Task<InvitationAcceptResponse> AcceptPendingInvitationAsync(string recipientMemberId, string invitationId, string idempotencyKey, CancellationToken ct);
    Task RevokeInvitationAsync(string ownerMemberId, string invitationId, CancellationToken ct);
    Task DeleteContactAsync(string ownerMemberId, string linkId, CancellationToken ct);
    Task RemoveConnectionAsync(string memberId, string connectionId, CancellationToken ct);
    Task<MemberDiscoveryPreferenceResponse> GetDiscoveryPreferenceAsync(string memberId, CancellationToken ct);
    Task<MemberDiscoveryPreferenceResponse> SaveDiscoveryPreferenceAsync(string memberId, MemberDiscoveryPreferenceRequest request, string expectedETag, CancellationToken ct);
    Task<InAppNotificationPage> GetInAppNotificationsAsync(string memberId,string? cursor,int limit,CancellationToken ct);
}

public interface ISocialCapitalService
{
    Task<VentureResponse> CreateVentureAsync(string ownerMemberId, VentureCreateRequest request, CancellationToken ct);
    Task<IReadOnlyList<VentureResponse>> ListVenturesAsync(string ownerMemberId, CancellationToken ct);
    Task<VentureResponse> GetVentureAsync(string ownerMemberId, string ventureId, CancellationToken ct);
    Task<ContactImportResponse> ImportContactsAsync(string ownerMemberId, ContactImportRequest request, CancellationToken ct);
    Task<ContactMatchListResponse> MatchContactsAsync(string memberId, ContactMatchRequest request, CancellationToken ct);
    Task<InviteBatchResponse> CreateInviteBatchAsync(string ownerMemberId, InviteBatchCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<InvitationAcceptResponse> AcceptInvitationAsync(string recipientMemberId, string token, string idempotencyKey, CancellationToken ct);
    Task<SciContactPage> GetSciAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct, string? band = null, string? contactMemberId = null, string? linkId = null);
    Task<SciSummaryResponse> GetSciSummaryAsync(string ownerMemberId, CancellationToken ct);
    Task<SciHistoryResponse> GetSciHistoryAsync(string ownerMemberId, string? range, CancellationToken ct);
    Task<SciReachOutPage> GetReachOutAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct);
    Task<RelationshipOutcomeResponse> CreateOutcomeAsync(string memberId, RelationshipOutcomeCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<RelationshipOutcomeResponse> DecideOutcomeAsync(string memberId, string outcomeId, RelationshipOutcomeDecisionRequest request, string idempotencyKey, CancellationToken ct);
    Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId, bool pendingOnly, string? cursor, int limit, CancellationToken ct);
    Task<RelationshipInteractionResponse> GetMeetingAsync(string memberId, string commitId, CancellationToken ct);
    Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId, MeetingResponseRequest request, string idempotencyKey, CancellationToken ct);
    Task<ImportedContactPage> ListContactsAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct);
    Task<InviteBatchDetailResponse> GetInviteBatchAsync(string ownerMemberId, string batchId, CancellationToken ct);
    Task<InvitationDispatch> ResendInvitationAsync(string ownerMemberId, string invitationId, InvitationResendRequest request, string idempotencyKey, CancellationToken ct);
    Task<InvitationPreviewResponse> OpenInvitationAsync(string viewerMemberId, string token, CancellationToken ct);
    Task<PendingInvitationPage> ListPendingInvitationsAsync(string memberId, string? cursor, int limit, CancellationToken ct);
    Task<InvitationAcceptResponse> AcceptPendingInvitationAsync(string recipientMemberId, string invitationId, string idempotencyKey, CancellationToken ct);
    Task RevokeInvitationAsync(string ownerMemberId, string invitationId, CancellationToken ct);
    Task DeleteContactAsync(string ownerMemberId, string linkId, CancellationToken ct);
    Task RemoveConnectionAsync(string memberId, string connectionId, CancellationToken ct);
    Task<MemberDiscoveryPreferenceResponse> GetDiscoveryPreferenceAsync(string memberId, CancellationToken ct);
    Task<MemberDiscoveryPreferenceResponse> SaveDiscoveryPreferenceAsync(string memberId, MemberDiscoveryPreferenceRequest request, string expectedETag, CancellationToken ct);
    Task<InAppNotificationPage> GetInAppNotificationsAsync(string memberId,string? cursor,int limit,CancellationToken ct);
}

public sealed class SocialCapitalService(ISocialCapitalRepository repository, IIdentityProtector identityProtector) : ISocialCapitalService
{
    public Task<VentureResponse> CreateVentureAsync(string ownerMemberId, VentureCreateRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.VentureId) || request.VentureId.Length > 64 || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 250)
            throw new DomainException("VENTURE_INVALID");
        if (request.GeographyCodes?.Count > 20 || request.GeographyCodes?.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 64) == true)
            throw new DomainException("VENTURE_GEOGRAPHY_INVALID");
        return repository.CreateVentureAsync(ownerMemberId, request, ct);
    }

    public Task<IReadOnlyList<VentureResponse>> ListVenturesAsync(string ownerMemberId, CancellationToken ct) =>
        repository.ListVenturesAsync(ownerMemberId, ct);

    public async Task<VentureResponse> GetVentureAsync(string ownerMemberId, string ventureId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ventureId) || ventureId.Length > 64) throw new DomainException("VENTURE_INVALID");
        return await repository.GetVentureAsync(ownerMemberId, ventureId, ct)
            ?? throw new DomainException("VENTURE_NOT_FOUND", 404);
    }

    public Task<ContactImportResponse> ImportContactsAsync(string ownerMemberId, ContactImportRequest request, CancellationToken ct)
    {
        if (request.Contacts.Count is < 1 or > 500 || request.RetentionDays is < 30 or > 730)
            throw new DomainException("CONTACT_IMPORT_INVALID");
        var duplicateIds = request.Contacts.Select(x => x.ContactRecordId).Concat(request.Contacts.Select(x => x.LinkId)).GroupBy(x => x, StringComparer.Ordinal).Any(x => x.Count() > 1);
        if (duplicateIds) throw new DomainException("CONTACT_IMPORT_DUPLICATE_ID");

        var protectedContacts = request.Contacts.Select(item =>
        {
            if (string.IsNullOrWhiteSpace(item.ContactRecordId) || item.ContactRecordId.Length > 64
                || string.IsNullOrWhiteSpace(item.LinkId) || item.LinkId.Length > 64
                || string.IsNullOrWhiteSpace(item.Label) || item.Label.Length > 250
                || TooLong(item.JobTitle, 250) || TooLong(item.Company, 250)
                || TooLong(item.Industry, 160) || TooLong(item.City, 160)
                || (string.IsNullOrWhiteSpace(item.Email) && string.IsNullOrWhiteSpace(item.Phone)))
                throw new DomainException("CONTACT_IMPORT_INVALID");

            byte[]? ProtectOptional(string? value, string fieldName) => string.IsNullOrWhiteSpace(value)
                ? null
                : identityProtector.ProtectContactField(ownerMemberId, item.ContactRecordId, fieldName, value);

            return new ProtectedContactImport(
                item.ContactRecordId,
                item.LinkId,
                identityProtector.ProtectContactLabel(ownerMemberId, item.ContactRecordId, item.Label),
                string.IsNullOrWhiteSpace(item.Email) ? null : identityProtector.EmailLookupHash(item.Email),
                string.IsNullOrWhiteSpace(item.Phone) ? null : identityProtector.PhoneLookupHash(item.Phone),
                ProtectOptional(item.JobTitle, "JOB_TITLE"),
                ProtectOptional(item.Company, "COMPANY"),
                ProtectOptional(item.Industry, "INDUSTRY"),
                ProtectOptional(item.City, "CITY"));
        }).ToArray();
        return repository.ImportContactsAsync(ownerMemberId, protectedContacts, request.RetentionDays, ct);
    }

    // Return profiles only where discovery is allowed. Invitation eligibility is separate.
    // Read-only: contacts are hashed for the lookup and never stored or logged.
    public async Task<ContactMatchListResponse> MatchContactsAsync(string memberId, ContactMatchRequest request, CancellationToken ct)
    {
        if (request.Contacts is null || request.Contacts.Count is < 1 or > 500
            || request.Contacts.Any(x => string.IsNullOrWhiteSpace(x.Ref) || x.Ref.Length > 64 || TooLong(x.Email, 320) || TooLong(x.Phone, 32))
            || request.Contacts.Select(x => x.Ref).Distinct(StringComparer.Ordinal).Count() != request.Contacts.Count)
            throw new DomainException("CONTACT_MATCH_INVALID");

        var identities = new List<ContactIdentityHash>(request.Contacts.Count);
        foreach (var item in request.Contacts)
        {
            Add(item.Ref, "EMAIL", item.Email, identityProtector.EmailLookupHash);
            Add(item.Ref, "PHONE", item.Phone, identityProtector.PhoneLookupHash);
        }
        return identities.Count == 0 ? new([], []) : await repository.MatchContactsAsync(memberId, identities, ct);

        // An address book holds odd values: one that isn't a valid email or phone matches nobody.
        void Add(string contactRef, string type, string? value, Func<string, string> hash)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            try { identities.Add(new(contactRef, type, hash(value))); }
            catch (DomainException) { }
        }
    }

    public Task<InviteBatchResponse> CreateInviteBatchAsync(string ownerMemberId, InviteBatchCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.BatchId) || request.BatchId.Length > 64 || request.LinkIds.Count is < 1 or > 20
            || request.LinkIds.Distinct(StringComparer.Ordinal).Count() != request.LinkIds.Count || request.ExpiresInDays is < 1 or > 30)
            throw new DomainException("INVITE_BATCH_INVALID");
        return repository.CreateInviteBatchAsync(ownerMemberId, request, idempotencyKey, ct);
    }

    public Task<InvitationAcceptResponse> AcceptInvitationAsync(string recipientMemberId, string token, string idempotencyKey, CancellationToken ct)
    {
        if (!IsToken(token)) throw new DomainException("INVITATION_TOKEN_INVALID");
        return repository.AcceptInvitationAsync(recipientMemberId, token.ToLowerInvariant(), idempotencyKey, ct);
    }

    public Task<SciContactPage> GetSciAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct, string? band = null, string? contactMemberId = null, string? linkId = null)
    {
        if (limit is < 1 or > 100 || band is not (null or "NETWORK" or "WAITLIST" or "REPOSITORY")) throw new DomainException("SCI_QUERY_INVALID");
        if (contactMemberId is not null && (string.IsNullOrWhiteSpace(contactMemberId) || contactMemberId.Length > 64))
            throw new DomainException("SCI_QUERY_INVALID");
        if (linkId is not null && (string.IsNullOrWhiteSpace(linkId) || linkId.Length > 64))
            throw new DomainException("SCI_QUERY_INVALID");
        return repository.GetSciAsync(ownerMemberId, cursor, limit, ct, band, contactMemberId, linkId);
    }

    public Task<SciSummaryResponse> GetSciSummaryAsync(string ownerMemberId, CancellationToken ct) =>
        repository.GetSciSummaryAsync(ownerMemberId, ct);

    // range is 30d (default), 90d or 1y, counted in UTC days back from today inclusive.
    public async Task<SciHistoryResponse> GetSciHistoryAsync(string ownerMemberId, string? range, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(range) ? "30d" : range.Trim().ToLowerInvariant();
        var days = key switch { "30d" => 30, "90d" => 90, "1y" => 365, _ => throw new DomainException("SCI_QUERY_INVALID") };
        var from = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1 - days);
        return new(key, from, await repository.GetSciHistoryAsync(ownerMemberId, from, ct));
    }

    public Task<SciReachOutPage> GetReachOutAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100) throw new DomainException("SCI_REACH_OUT_QUERY_INVALID");
        return repository.GetReachOutAsync(ownerMemberId, cursor, limit, ct);
    }

    public Task<RelationshipOutcomeResponse> CreateOutcomeAsync(string memberId, RelationshipOutcomeCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OutcomeId) || request.OutcomeId.Length > 64 || request.OutcomeId.StartsWith("commit_meeting_", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(request.ContactMemberId) || request.ContactMemberId.Length > 64
            || request.ContactMemberId == memberId || request.OutcomeType is not ("MEETING" or "INTRODUCTION" or "RESULT")
            || (request.OutcomeType == "RESULT") != !string.IsNullOrWhiteSpace(request.ResultType)
            || request.ResultType?.Length > 32 || request.OccurredAt > DateTimeOffset.UtcNow.AddMinutes(5))
            throw new DomainException("RELATIONSHIP_OUTCOME_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        return repository.CreateOutcomeAsync(memberId, request, idempotencyKey, ct);
    }

    public Task<RelationshipOutcomeResponse> DecideOutcomeAsync(string memberId, string outcomeId, RelationshipOutcomeDecisionRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(outcomeId) || outcomeId.Length > 64
            || request.Decision is not ("CONFIRM" or "DENY" or "WITHDRAW"))
            throw new DomainException("RELATIONSHIP_OUTCOME_DECISION_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        return repository.DecideOutcomeAsync(memberId, outcomeId, request, idempotencyKey, ct);
    }

    public Task<ImportedContactPage> ListContactsAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100) throw new DomainException("CONTACT_QUERY_INVALID");
        return repository.ListContactsAsync(ownerMemberId, cursor, limit, ct);
    }

    public Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId, bool pendingOnly, string? cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100 || (!pendingOnly && string.IsNullOrWhiteSpace(contactMemberId))
            || contactMemberId?.Length > 64 || contactMemberId == memberId)
            throw new DomainException("RELATIONSHIP_INTERACTION_QUERY_INVALID");
        return repository.GetInteractionsAsync(memberId, contactMemberId, pendingOnly, cursor, limit, ct);
    }

    public async Task<RelationshipInteractionResponse> GetMeetingAsync(string memberId, string commitId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(commitId) || commitId.Length > 64) throw new DomainException("MEETING_NOT_FOUND", 404);
        return await repository.GetMeetingAsync(memberId, commitId, ct) ?? throw new DomainException("MEETING_NOT_FOUND", 404);
    }

    public Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId, MeetingResponseRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(commitId) || commitId.Length > 64 || request.Decision is not ("CONFIRM" or "DENY")
            || (request.MeetingResultCode is not null && (request.Decision != "CONFIRM" || request.MeetingResultCode is not
                ("GOT_TO_KNOW" or "FOLLOW_UP" or "BUSINESS_OPPORTUNITY" or "INTRODUCTION" or "COLLABORATION" or "NO_FURTHER_ACTION"
                    or "STRONG_FIT" or "USEFUL" or "NOT_A_FIT"))))
            throw new DomainException("MEETING_RESPONSE_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        return repository.RespondToMeetingAsync(memberId, commitId, request, idempotencyKey, ct);
    }

    public async Task<InviteBatchDetailResponse> GetInviteBatchAsync(string ownerMemberId, string batchId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(batchId) || batchId.Length > 64) throw new DomainException("INVITE_BATCH_INVALID");
        return await repository.GetInviteBatchAsync(ownerMemberId, batchId, ct)
            ?? throw new DomainException("INVITE_BATCH_NOT_FOUND", 404);
    }

    public Task<InvitationDispatch> ResendInvitationAsync(string ownerMemberId, string invitationId, InvitationResendRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (!IsInvitationId(invitationId) || request.ExpiresInDays is < 1 or > 30) throw new DomainException("INVITATION_RESEND_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        return repository.ResendInvitationAsync(ownerMemberId, invitationId.ToLowerInvariant(), request.ExpiresInDays, idempotencyKey, ct);
    }

    public Task<InvitationPreviewResponse> OpenInvitationAsync(string viewerMemberId, string token, CancellationToken ct)
    {
        if (!IsToken(token)) throw new DomainException("INVITATION_TOKEN_INVALID");
        return repository.OpenInvitationAsync(viewerMemberId, token.ToLowerInvariant(), ct);
    }

    public Task<PendingInvitationPage> ListPendingInvitationsAsync(string memberId, string? cursor, int limit, CancellationToken ct) =>
        repository.ListPendingInvitationsAsync(memberId, cursor, Math.Clamp(limit, 1, 100), ct);

    public Task<InvitationAcceptResponse> AcceptPendingInvitationAsync(string recipientMemberId, string invitationId, string idempotencyKey, CancellationToken ct)
    {
        if (!IsInvitationId(invitationId)) throw new DomainException("INVITATION_NOT_FOUND", 404);
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        return repository.AcceptPendingInvitationAsync(recipientMemberId, invitationId.ToLowerInvariant(), idempotencyKey, ct);
    }

    public Task RevokeInvitationAsync(string ownerMemberId, string invitationId, CancellationToken ct)
    {
        if (!IsInvitationId(invitationId)) throw new DomainException("INVITATION_NOT_FOUND", 404);
        return repository.RevokeInvitationAsync(ownerMemberId, invitationId.ToLowerInvariant(), ct);
    }

    public Task DeleteContactAsync(string ownerMemberId, string linkId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(linkId) || linkId.Length > 64) throw new DomainException("CONTACT_LINK_INVALID");
        return repository.DeleteContactAsync(ownerMemberId, linkId, ct);
    }

    public Task RemoveConnectionAsync(string memberId, string connectionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || connectionId.Length > 64) throw new DomainException("CONNECTION_NOT_FOUND", 404);
        return repository.RemoveConnectionAsync(memberId, connectionId, ct);
    }

    public Task<MemberDiscoveryPreferenceResponse> GetDiscoveryPreferenceAsync(string memberId, CancellationToken ct) =>
        repository.GetDiscoveryPreferenceAsync(memberId, ct);

    public Task<MemberDiscoveryPreferenceResponse> SaveDiscoveryPreferenceAsync(string memberId, MemberDiscoveryPreferenceRequest request, string expectedETag, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedETag)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        return repository.SaveDiscoveryPreferenceAsync(memberId, request, expectedETag, ct);
    }

    public Task<InAppNotificationPage> GetInAppNotificationsAsync(string memberId,string? cursor,int limit,CancellationToken ct)
    {
        if(limit is <1 or >100) throw new DomainException("NOTIFICATION_QUERY_INVALID");
        return repository.GetInAppNotificationsAsync(memberId,cursor,limit,ct);
    }

    private static bool IsToken(string token) => token.Length == 64 && token.All(Uri.IsHexDigit);
    private static bool TooLong(string? value, int maximum) => value?.Trim().Length > maximum;
    // Invitation IDs are the first 16 hex characters of a SHA-256 (see NpgsqlSocialCapitalRepository).
    private static bool IsInvitationId(string invitationId) => invitationId.Length == 16 && invitationId.All(Uri.IsHexDigit);
}
