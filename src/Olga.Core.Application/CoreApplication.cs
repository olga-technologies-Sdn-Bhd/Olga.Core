using System.Globalization;
using System.Text;
using System.Text.Json;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Application;

public sealed record IncomingCursor(DateTimeOffset CreatedAt, string RequestId)
{
    public const int PageSize = 100;

    public static string Encode(IncomingCommitResponse row) => Encode(row.CreatedAt, row.RequestId);
    public static string Encode(DateTimeOffset createdAt, string requestId) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new IncomingCursor(createdAt, requestId)));

    public static IncomingCursor Parse(string token)
    {
        if (token.Length <= 512)
        {
            try
            {
                var value = JsonSerializer.Deserialize<IncomingCursor>(Convert.FromBase64String(token));
                if (value?.RequestId is { Length: > 0 and <= 64 } && value.CreatedAt.Offset == TimeSpan.Zero) return value;
            }
            catch (Exception ex) when (ex is FormatException or JsonException) { }
        }
        throw new DomainException("CURSOR_INVALID");
    }
}

public interface ICoreStore
{
    bool IsRelational { get; }
    IQueryable<MemberProfile> Profiles { get; }
    IQueryable<Community> Communities { get; }
    IQueryable<AdminPrincipal> AdminPrincipals { get; }
    IQueryable<AdminCommunityAccess> AdminCommunityAccess { get; }
    IQueryable<AdminEventAccess> AdminEventAccess { get; }
    IQueryable<AuditEvent> AuditEvents { get; }
    IQueryable<MemberProfileImage> ProfileImages { get; }
    IQueryable<Sector> Sectors { get; }
    IQueryable<MemberSector> MemberSectors { get; }
    IQueryable<SectorQuestionnaire> SectorQuestionnaires { get; }
    IQueryable<ProfileQuestion> ProfileQuestions { get; }
    IQueryable<SectorQuestionnaireQuestion> SectorQuestionnaireQuestions { get; }
    IQueryable<MemberQuestionnaireResponse> QuestionnaireResponses { get; }
    IQueryable<MemberQuestionAnswer> QuestionAnswers { get; }
    IQueryable<MemberAccount> Accounts { get; }
    IQueryable<MemberIdentity> Identities { get; }
    IQueryable<ConsentPolicy> ConsentPolicies { get; }
    IQueryable<MemberConsent> Consents { get; }
    IQueryable<EventRecord> Events { get; }
    IQueryable<VenuePackage> VenuePackages { get; }
    IQueryable<VenueImage> VenueImages { get; }
    IQueryable<Venue> Venues { get; }
    IQueryable<EventMatchingPolicy> MatchingPolicies { get; }
    IQueryable<EventRegistration> Registrations { get; }
    IQueryable<LivePreference> LivePreferences { get; }
    Task LockEventResourceAsync(string eventId, CancellationToken ct);
    Task<bool> CanReceiveCommitAsync(string recipient, string sender, string eventId, string policy, long? matchId, CancellationToken ct);
    Task<(PrimaryIntentStatus Primary, bool EventReady)> ReadIntentAsync(string memberId, string? eventId, CancellationToken ct);
    Task<bool> RemovePrimaryIntentAsync(string memberId, string version, CancellationToken ct);
    Task<bool> RetryScoringAsync(string memberId, CancellationToken ct);
    Task<DateTimeOffset?> ReadyUntilAsync(string memberId, string intentId, CancellationToken ct);
    IQueryable<LiveModeSession> LiveSessions { get; }
    IQueryable<EventPresence> Presence { get; }
    IQueryable<ConnectionRequest> ConnectionRequests { get; }
    IQueryable<Connection> Connections { get; }
    Task<HashSet<string>> GetPhoneContactConnectionsAsync(string memberId, CancellationToken ct);
    IQueryable<MemberBlock> Blocks { get; }
    IQueryable<Conversation> Conversations { get; }
    IQueryable<ConversationParticipant> ConversationParticipants { get; }
    IQueryable<Message> Messages { get; }
    IQueryable<MessageReceipt> MessageReceipts { get; }
    IQueryable<FileAsset> FileAssets { get; }
    IQueryable<FileAssetLink> FileAssetLinks { get; }
    IQueryable<NotificationPreference> NotificationPreferences { get; }
    IQueryable<ProfileFieldVisibility> FieldVisibilities { get; }
    IQueryable<MemberDevice> Devices { get; }
    IQueryable<PushToken> PushTokens { get; }
    IQueryable<PrivacyRequest> PrivacyRequests { get; }
    IQueryable<PrivacyRequestTask> PrivacyTasks { get; }
    IQueryable<SyncChange> SyncChanges { get; }
    IQueryable<ModerationCase> ModerationCases { get; }
    IQueryable<MemberReport> MemberReports { get; }
    IQueryable<IdempotencyRecord> IdempotencyRecords { get; }
    Task<TimeSpan> ReservePhoneAttemptAsync(string phoneHash, PhoneAttemptLimit limit, DateTimeOffset now, CancellationToken ct);
    Task<IdempotencyClaim> ClaimIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, DateTimeOffset now, DateTimeOffset leaseExpiresAt, CancellationToken ct);
    Task CompleteIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, short statusCode, string? responseRef, DateTimeOffset expiresAt, CancellationToken ct);
    Task ReleaseIdempotencyAsync(string scope, string actorId, string idempotencyKey, string requestHash, CancellationToken ct);
    Task<T> RunEventWriteAsync<T>(string resourceLock, string? replayLock, Func<Task<T>> action, CancellationToken ct);
    Task CreateMemberAsync(NewMemberRegistration member, CancellationToken ct);
    Task EnsureMemberAsync(string memberId, CancellationToken ct);
    // Stamps verified_at on an identity (and its member) the caller has just proven, leaving an existing stamp as is.
    Task MarkIdentityVerifiedAsync(long identityId, string memberId, CancellationToken ct);
    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task SaveAsync(CancellationToken ct);
    Task<(string ConnectionId, string ConversationId)> AcceptConnectionRequestAsync(
        string requestId, string recipientId, string connectionId, string conversationId,
        string idempotencyKey, string requestHash, IReadOnlyList<ConnectedContactSeed> contacts, CancellationToken ct);
    Task<Message> SaveMessageAsync(string memberId, string conversationId, MessageCreateRequest request, string idempotencyKey, string requestHash, CancellationToken ct);
    Task<MessageReceipt> SaveMessageReceiptAsync(string memberId, string messageId, MessageReceiptRequest request, string idempotencyKey, string requestHash, CancellationToken ct);
    // Reads nlp.nlp_match_result scores; empty when the store has no NLP data.
    Task<IReadOnlyList<MatchScore>> GetMatchScoresAsync(long[] matchResultIds, CancellationToken ct);
    // Reads the member's own nlp.nlp_intent rows; empty when the store has no NLP data.
    Task<IReadOnlyList<ExportIntent>> GetMemberIntentsAsync(string memberId, CancellationToken ct, bool sharingOnly = false);
    Task<IReadOnlyList<string>> GetActiveVentureIdsAsync(string memberId, CancellationToken ct);
    // Distinct eligible NLP match pairs found in an event; null when the store has no NLP data or no read access.
    Task<IReadOnlyList<(string RequesterId, string CandidateId)>?> GetEventMatchPairsAsync(string eventId, CancellationToken ct);
}

public sealed record ConnectedContactSeed(
    string ContactRecordId,
    string LinkId,
    string OwnerMemberId,
    string ContactMemberId,
    byte[] LabelCiphertext);

public sealed record MatchScore(long MatchResultId, string RequesterId, string CandidateId, decimal Score);
public sealed record PhoneRetryAfter(int Seconds);

public sealed record PhoneAttemptLimit(string Scope, int Permits, TimeSpan Cooldown)
{
    public static readonly PhoneAttemptLimit Send = new("iam.phone_verification.send_limit", 5, TimeSpan.FromMinutes(1));
    public static readonly PhoneAttemptLimit Check = new("iam.phone_verification.check_limit", 10, TimeSpan.Zero);
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
}

public sealed record IdempotencyClaim(bool Acquired, string RequestHash, short? StatusCode, string? ResponseRef, DateTimeOffset ExpiresAt);

public interface ICoreService
{
    Task<MemberRegistrationResponse> RegisterMemberAsync(string communityId, MemberCreateRequest request, string idempotencyKey, CancellationToken ct);
    Task<MemberLookupResponse> LookupMemberByEmailAsync(MemberLookupRequest request, CancellationToken ct, bool emailProofVerified = false);
    Task<MemberLookupResponse> LookupMemberByPhoneAsync(PhoneMemberLookupRequest request, CancellationToken ct);
    Task<MemberLookupResponse> LinkVerifiedEmailAsync(LinkVerifiedEmailRequest request, string idempotencyKey, CancellationToken ct);
    Task<ProfileResponse> UpdateContactAsync(string memberId, MemberContactUpdateRequest request, string idempotencyKey, string? ifMatch, CancellationToken ct, VerifiedLogin? social = null);
    Task<PhoneVerificationStartResponse> StartPhoneVerificationAsync(PhoneVerificationStartRequest request, string idempotencyKey, CancellationToken ct);
    Task<PhoneVerificationCheckResponse> CheckPhoneVerificationAsync(PhoneVerificationCheckRequest request, string idempotencyKey, CancellationToken ct);
    Task ProvisionMemberAsync(string memberId, CancellationToken ct);
    Task<ProfileResponse> GetOwnProfileAsync(string memberId, CancellationToken ct);
    Task<ProfileResponse> GetVisibleProfileAsync(string actorId, string memberId, CancellationToken ct);
    Task<FieldVisibilityPage> GetFieldVisibilityAsync(string memberId, CancellationToken ct);
    Task<FieldVisibilityResponse> SetFieldVisibilityAsync(string memberId, string fieldCode, FieldVisibilityUpdateRequest request, string? ifMatch, string correlationId, CancellationToken ct);
    Task<ProfileResponse> UpdateProfileAsync(string memberId, ProfileUpdateRequest request, string? ifMatch, CancellationToken ct);
    Task<IReadOnlyList<IndustryResponse>> GetIndustriesAsync(CancellationToken ct);
    Task<IndustryQuestionnaireResponse> GetIndustryQuestionnaireAsync(string sectorCode, CancellationToken ct);
    Task<MemberIndustryQuestionnaireResponse> GetMemberIndustryQuestionnaireAsync(string memberId, CancellationToken ct);
    Task<IndustryQuestionnaireSubmissionResponse> SaveIndustryQuestionnaireAsync(string memberId, IndustryQuestionnaireSubmitRequest request, string idempotencyKey, string? ifMatch, CancellationToken ct);
    Task<ProfileImageUploadResponse> UploadProfileImageAsync(string memberId, Stream content, long contentLength, string declaredContentType, string idempotencyKey, string? ifMatch, CancellationToken ct);
    Task<ProfileResponse> DeleteProfileImageAsync(string memberId, string idempotencyKey, string? ifMatch, CancellationToken ct);
    Task<ProfileImageContent> GetVisibleProfileImageAsync(string actorId, string memberId, string size, CancellationToken ct);
    Task<ConsentResponse> RecordConsentAsync(string memberId, ConsentRequest request, CancellationToken ct);
    Task<ActiveConsentPolicyResponse> GetActiveConsentPolicyAsync(string memberId, string purposeCode, CancellationToken ct);
    // memberId is optional: when supplied, each event carries registration state for that member.
    Task<IReadOnlyList<EventResponse>> GetEventsAsync(string? memberId, CancellationToken ct);
    Task<EventHistoryPage> PageEventHistoryAsync(string memberId, string? cursor, int? limit, CancellationToken ct);
    Task<EventResponse> GetEventHistoryAsync(string memberId, string eventId, CancellationToken ct);
    Task<IReadOnlyList<VenueResponse>> GetVenuesAsync(string memberId, CancellationToken ct);
    Task<VenueDetailResponse> GetVenueAsync(string memberId, string venueId, CancellationToken ct);
    Task<IReadOnlyList<MemberUpdateResponse>> GetUpdatesAsync(string memberId, CancellationToken ct);
    Task<RegistrationResponse> RegisterAsync(string memberId, string eventId, CancellationToken ct);
    Task<RegistrationResponse> CheckInAsync(string memberId, string eventId, EventCheckInRequest request, CancellationToken ct);
    Task<EventAttendeesResponse> GetEventAttendeesAsync(string memberId, string eventId, CancellationToken ct);
    Task<PrimaryIntentStatus> PrimaryIntentAsync(string memberId, CancellationToken ct);
    Task RemovePrimaryIntentAsync(string memberId, string version, CancellationToken ct);
    Task RetryScoringAsync(string memberId, CancellationToken ct);
    LiveStatusResponse LiveStatus(string memberId);
    Task<LiveStatusResponse> SetLivePreferenceAsync(string memberId, LivePreferenceUpdate body, string version, CancellationToken ct);
    Task<LiveStatusResponse> ShareIntentAsync(string memberId, ShareIntentRequest body, string version, CancellationToken ct);
    Task<LiveModeResponse> StartLiveModeAsync(string memberId, string eventId, LiveModeRequest request, CancellationToken ct);
    Task StopLiveModeAsync(string memberId, string eventId, CancellationToken ct, string? expectedSessionId = null, string? version = null);
    // A retry with the same Idempotency-Key returns the session without extending it again.
    Task<LiveModeResponse> ExtendLiveModeAsync(string memberId, string eventId, LiveModeExtendRequest request, string idempotencyKey, CancellationToken ct, string? version = null);
    Task RecordPresenceAsync(string memberId, string eventId, PresenceRequest request, CancellationToken ct);
    // With context_id set the request is a Commit for that event.
    IReadOnlyList<NearbyDecisionResponse> NearbyDecisions(string memberId, string[] requestIds, CancellationToken ct);
    Task<bool> CanDeliverNearbyAsync(string memberId, string requestId, string nearbyId, string peerId, string kind, CancellationToken ct);
    Task<ConnectionRequestResponse> CreateConnectionRequestAsync(string senderId, ConnectionRequestCreate request, string idempotencyKey, CancellationToken ct);
    // Null when a Commit is declined: nothing is returned or observable to the sender.
    Task<ConnectionResponse?> DecideConnectionRequestAsync(string memberId, string requestId, ConnectionDecisionRequest request, string idempotencyKey, CancellationToken ct);
    Task<CommitQuotaResponse> GetCommitQuotaAsync(string memberId, string eventId, CancellationToken ct);
    Task<IReadOnlyList<MeetingSpotResponse>> GetMeetingSpotsAsync(string memberId, string eventId, CancellationToken ct);
    Task<IReadOnlyList<IncomingCommitResponse>> GetIncomingCommitsAsync(string memberId, string? eventId, CancellationToken ct, string? cursor = null);
    Task<IReadOnlyList<OutgoingCommitResponse>> GetOutgoingCommitsAsync(string memberId, string? eventId, CancellationToken ct, string? cursor = null);
    // Report or block the sender of a Commit sent to me, by request ID, so the sender is never revealed. 404 COMMIT_NOT_FOUND unless I am the recipient.
    Task<MemberReportResponse> ReportIncomingCommitAsync(string memberId, string requestId, CommitReportRequest request, CancellationToken ct);
    Task BlockIncomingCommitSenderAsync(string memberId, string requestId, CancellationToken ct);
    Task BlockAsync(string memberId, BlockRequest request, CancellationToken ct);
    // Members I blocked and haven't unblocked, newest first.
    Task<IReadOnlyList<BlockedMemberResponse>> GetBlocksAsync(string memberId, CancellationToken ct);
    // Restores nothing: a connection or chat ended by the block stays ended.
    Task UnblockAsync(string memberId, string blockedMemberId, CancellationToken ct);
    Task<IReadOnlyList<ConnectionResponse>> GetConnectionsAsync(string memberId, CancellationToken ct);
    // Newest activity first; cursor is the opaque next_cursor from the previous page.
    Task<ConversationListResponse> GetConversationsAsync(string memberId, string? cursor, int limit, CancellationToken ct);
    Task<ConversationResponse> GetConversationAsync(string memberId, string conversationId, CancellationToken ct);
    Task<ConversationResponse> MarkConversationReadAsync(string memberId, string conversationId, ConversationReadRequest request, string idempotencyKey, CancellationToken ct);
    Task<ConversationResponse> MuteConversationAsync(string memberId, string conversationId, ConversationMuteRequest request, CancellationToken ct);
    // Stores a photo, PDF or voice note for a FILE message in this conversation; it expires unless sent.
    Task<ChatAttachmentUploadResponse> UploadChatAttachmentAsync(string memberId, string conversationId, Stream content, long contentLength, string? declaredContentType, string? fileName, string idempotencyKey, CancellationToken ct);
    Task<MessageResponse> SendMessageAsync(string memberId, string conversationId, MessageCreateRequest request, string idempotencyKey, CancellationToken ct);
    // Either participant of an open conversation; served only once the file has been scanned clean.
    Task<ChatFileContent> GetMessageAttachmentAsync(string memberId, string messageId, CancellationToken ct);
    // Tells the other member "typing…" in realtime; nothing is stored. Forbidden like sending.
    Task StartTypingAsync(string memberId, string conversationId, CancellationToken ct);
    Task<MessageReceiptResponse> SaveMessageReceiptAsync(string memberId, string messageId, MessageReceiptRequest request, string idempotencyKey, CancellationToken ct);
    Task DeleteMessageAsync(string memberId, string messageId, CancellationToken ct);
    Task<MessageReportResponse> ReportMessageAsync(string memberId, string messageId, MessageReportRequest request, CancellationToken ct);
    Task<MemberReportResponse> ReportMemberAsync(string memberId, string reportedMemberId, MemberReportRequest request, CancellationToken ct);
    Task<IReadOnlyList<MessageResponse>> GetMessagesAsync(string memberId, string conversationId, long after, int limit, CancellationToken ct);
    Task<MessageHistoryResponse> GetMessageHistoryAsync(string memberId, string conversationId, string? cursor, int limit, CancellationToken ct);
    Task<NotificationPreferenceResponse> SetNotificationPreferenceAsync(string memberId, NotificationPreferenceRequest request, CancellationToken ct);
    Task<IReadOnlyList<NotificationPreferenceResponse>> GetNotificationPreferencesAsync(string memberId, CancellationToken ct);
    // Registers or refreshes this installation for the member; with a push token, replaces the device's previous token.
    Task<DeviceResponse> RegisterDeviceAsync(string memberId, string deviceId, DeviceRegistrationRequest request, CancellationToken ct);
    // Sign-out: the device stops receiving pushes. 404 DEVICE_NOT_FOUND unless the device is the member's.
    Task RevokeDeviceAsync(string memberId, string deviceId, CancellationToken ct);
    Task<PrivacyRequestResponse> CreatePrivacyRequestAsync(string memberId, PrivacyRequestCreate request, CancellationToken ct, VerifiedLogin? socialProof = null);
    Task<IReadOnlyList<PrivacyRequestResponse>> GetPrivacyRequestsAsync(string memberId, CancellationToken ct);
    // Also records a completed EXPORT privacy request so admin can see it happened.
    Task<DataExportResponse> ExportMyDataAsync(string memberId, CancellationToken ct);
    Task<SyncResponse> GetChangesAsync(string memberId, long after, int limit, CancellationToken ct);
}

public sealed record ProfileImageContent(Stream Content, string ContentType, string ETag);

public interface IProfileImageStorage
{
    Task UploadAsync(string blobPath, Stream content, string contentType, CancellationToken ct);
    Task<Stream> OpenReadAsync(string blobPath, CancellationToken ct);
    Task<MalwareScanResult> GetMalwareScanResultAsync(string blobPath, CancellationToken ct);
    Task DeleteIfExistsAsync(string blobPath, CancellationToken ct);
}

public sealed record ProtectedIdentity(string Provider, string SubjectHash, byte[] SubjectCiphertext, string DisplayHint, bool IsPrimary, bool IsVerified);
public sealed record NewMemberRegistration(
    string MemberId,
    string CommunityId,
    string Locale,
    string DisplayName,
    string? Headline,
    string? ProfessionalSummary,
    string? RoleCategory,
    string Visibility,
    decimal CompletenessScore,
    IReadOnlyList<ProtectedIdentity> Identities);

public interface IIdentityProtector
{
    ProtectedIdentity ProtectEmail(string memberId, string value, bool isPrimary);
    ProtectedIdentity ProtectPhone(string memberId, string value, bool isPrimary, bool isVerified = false);
    // Keyed lookup hash for an email, identical to the SubjectHash ProtectEmail stores.
    string EmailLookupHash(string email);
    string PhoneLookupHash(string phone);
    string PhoneVerificationRequestHash(string phone, string code);
    byte[] ProtectContactLabel(string ownerMemberId, string contactRecordId, string label);
    string UnprotectContactLabel(string ownerMemberId, string contactRecordId, byte[] ciphertext);
    byte[] ProtectContactField(string ownerMemberId, string contactRecordId, string fieldName, string value);
    string CreateInvitationToken(string ownerMemberId, string batchId, string linkId, string idempotencyKey);
    // The secret half of an event's venue QR code; only the server can make or check it.
    string EventCheckInToken(string eventId);
    string? CreateDeferredCheckInTicket(string eventId, string token);
    string? ResolveDeferredCheckInEventId(string? ticket);
    // SubjectHash is the token's keyed fingerprint; DisplayHint is empty.
    ProtectedIdentity ProtectSubject(string owner, string provider, string subject);
    ProtectedIdentity ProtectPushToken(string deviceId, string provider, string token);
    string Unprotect(string memberId, string provider, byte[] ciphertext);
}

public sealed record PhoneVerificationProof(string Token, DateTimeOffset ExpiresAt);

public interface IPhoneVerificationProvider
{
    Task StartAsync(string phone, string channel, string rateLimitValue, CancellationToken ct);
    Task<PhoneVerificationProof> CheckAsync(string phone, string code, CancellationToken ct);
    PhoneVerificationProof RestoreProof(string phone, DateTimeOffset expiresAt);
    bool ValidateProof(string phone, string token);
}

public sealed class CoreService(ICoreStore store, IIdentityProtector identityProtector, IProfileImageStorage? profileImageStorage = null, IChatFileStorage? chatFileStorage = null, ChatFileOptions? chatFileOptions = null, IChatTypingPublisher? typingPublisher = null, IPhoneVerificationProvider? phoneVerificationProvider = null, IExportContactRepository? exportContactRepository = null) : ICoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<MemberRegistrationResponse> RegisterMemberAsync(string communityId, MemberCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(communityId) || communityId.Length > 64) throw new DomainException("COMMUNITY_ID_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 150) throw new DomainException("PROFILE_INVALID");
        if (request.Headline?.Length > 240 || request.ProfessionalSummary?.Length > 2000 || request.RoleCategory?.Length > 64) throw new DomainException("PROFILE_INVALID");
        if (request.Visibility is not ("PUBLIC" or "MEMBERS" or "CONNECTED" or "HIDDEN")) throw new DomainException("PROFILE_VISIBILITY_INVALID");
        if (string.IsNullOrWhiteSpace(request.Locale) || request.Locale.Length > 16) throw new DomainException("MEMBER_LOCALE_INVALID");
        if (string.IsNullOrWhiteSpace(request.Email) && string.IsNullOrWhiteSpace(request.Phone)) throw new DomainException("MEMBER_IDENTITY_REQUIRED");

        var memberHash = Hash("iam.register_member", communityId, idempotencyKey);
        var memberId = $"mem_{memberHash[..32]}";
        using var actor = CurrentActor.Use(memberId);
        var identities = new List<ProtectedIdentity>(2);
        if (request.PhoneVerificationToken is not null && string.IsNullOrWhiteSpace(request.Phone)) throw new DomainException("MEMBER_PHONE_INVALID");
        var phoneVerified = false;
        if (!string.IsNullOrWhiteSpace(request.PhoneVerificationToken))
        {
            phoneVerified = PhoneVerification().ValidateProof(request.Phone!, request.PhoneVerificationToken);
            if (!phoneVerified) throw new DomainException("PHONE_VERIFICATION_INVALID", 403);
        }
        if (!string.IsNullOrWhiteSpace(request.Phone) && !phoneVerified) throw new DomainException("PHONE_VERIFICATION_REQUIRED", 403);
        if (!string.IsNullOrWhiteSpace(request.Email)) identities.Add(identityProtector.ProtectEmail(memberId, request.Email, true));
        if (!string.IsNullOrWhiteSpace(request.Phone)) identities.Add(identityProtector.ProtectPhone(memberId, request.Phone, identities.Count == 0, phoneVerified));
        // An email or phone whose member is waiting for deletion can't come back as that member or a new one.
        foreach (var identity in identities)
        {
            var existing = store.Identities.Where(x => x.Provider == identity.Provider && x.ProviderSubjectHash == identity.SubjectHash).Select(x => x.MemberId).FirstOrDefault();
            if (existing is not null && IsDeletionPending(existing)) throw DeletionPending(existing);
        }

        var member = new NewMemberRegistration(
            memberId,
            communityId,
            request.Locale.Trim(),
            request.DisplayName.Trim(),
            request.Headline?.Trim(),
            request.ProfessionalSummary?.Trim(),
            request.RoleCategory?.Trim(),
            request.Visibility,
            new[] { request.DisplayName, request.Headline, request.ProfessionalSummary, request.RoleCategory }.Count(value => !string.IsNullOrWhiteSpace(value)) * 25m,
            identities);
        await store.CreateMemberAsync(member, ct);
        // A reused registration key must never return another identity's member.
        var registered = store.Identities.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && (x.Provider == "EMAIL" || x.Provider == "PHONE"))
            .Select(x => new { x.Provider, x.ProviderSubjectHash, x.DisplayHint }).ToList();
        if (registered.Count != identities.Count || identities.Any(proof => !registered.Any(x => x.Provider == proof.Provider && x.ProviderSubjectHash == proof.SubjectHash)))
            throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        return new MemberRegistrationResponse(memberId, registered.FirstOrDefault(x => x.Provider == "EMAIL")?.DisplayHint,
            registered.FirstOrDefault(x => x.Provider == "PHONE")?.DisplayHint, profile.Status, $"\"{profile.Version}\"");
    }

    public async Task<MemberLookupResponse> LookupMemberByEmailAsync(MemberLookupRequest request, CancellationToken ct, bool emailProofVerified = false)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Email)) throw new DomainException("MEMBER_IDENTITY_REQUIRED");
        var subjectHash = identityProtector.EmailLookupHash(request.Email);
        var identity = store.Identities
            .Where(x => x.Provider == "EMAIL" && x.ProviderSubjectHash == subjectHash && x.Status == "ACTIVE")
            .Select(x => new { x.Id, x.MemberId, x.VerifiedAt })
            .FirstOrDefault() ?? throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        var memberId = identity.MemberId;
        using var actor = CurrentActor.Use(memberId);
        if (IsDeletionPending(memberId)) throw DeletionPending(memberId);
        if (emailProofVerified && identity.VerifiedAt is null) await store.MarkIdentityVerifiedAsync(identity.Id, memberId, ct);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        var mapped = Map(profile);
        var verified = store.Identities.Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.VerifiedAt != null).Select(x => x.Provider).ToArray();
        return new MemberLookupResponse(mapped.MemberId, profile.DisplayName, mapped.ProfileStatus, mapped.ETag, emailProofVerified || verified.Contains("EMAIL"), verified.Contains("PHONE"));
    }

    public async Task<MemberLookupResponse> LookupMemberByPhoneAsync(PhoneMemberLookupRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Phone) || string.IsNullOrWhiteSpace(request.VerificationToken))
            throw new DomainException("PHONE_VERIFICATION_REQUIRED", 403);
        if (!PhoneVerification().ValidateProof(request.Phone, request.VerificationToken))
            throw new DomainException("PHONE_VERIFICATION_INVALID", 403);
        var subjectHash = identityProtector.PhoneLookupHash(request.Phone);
        // Match on the same key as ux_member_identity_provider_subject_hash, so sign-in finds every phone
        // that would make sign-up fail with MEMBER_IDENTITY_ALREADY_REGISTERED.
        var identity = store.Identities
            .Where(x => x.Provider == "PHONE" && x.ProviderSubjectHash == subjectHash)
            .Select(x => new { x.Id, x.MemberId, x.Status, x.VerifiedAt })
            .FirstOrDefault() ?? throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        var memberId = identity.MemberId;
        using var actor = CurrentActor.Use(memberId);
        if (IsDeletionPending(memberId)) throw DeletionPending(memberId);
        if (identity.Status != "ACTIVE") throw new DomainException("MEMBER_IDENTITY_REVOKED", 409);
        // Phones registered before OTP was required have no verified_at; the token above proves the number now.
        if (identity.VerifiedAt is null) await store.MarkIdentityVerifiedAsync(identity.Id, memberId, ct);
        // A member whose profile row is missing gets the draft onboarding starts from, as provisioning does.
        if (!store.Profiles.Any(x => x.MemberId == memberId)) await store.EnsureMemberAsync(memberId, ct);
        var profile = store.Profiles.Single(x => x.MemberId == memberId);
        var mapped = Map(profile);
        return new MemberLookupResponse(mapped.MemberId, profile.DisplayName, mapped.ProfileStatus, mapped.ETag,
            store.Identities.Any(x => x.MemberId == memberId && x.Provider == "EMAIL" && x.Status == "ACTIVE" && x.VerifiedAt != null), true);
    }

    public async Task<MemberLookupResponse> LinkVerifiedEmailAsync(LinkVerifiedEmailRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        // The API has validated the signed Entra email proof. Validate the phone proof as well.
        if (string.IsNullOrWhiteSpace(request.Phone) || string.IsNullOrWhiteSpace(request.PhoneVerificationToken) ||
            !PhoneVerification().ValidateProof(request.Phone, request.PhoneVerificationToken))
            throw new DomainException("PHONE_VERIFICATION_INVALID", 403);
        var emailHash = identityProtector.EmailLookupHash(request.Email);
        var phoneHash = identityProtector.PhoneLookupHash(request.Phone);
        var memberId = store.Identities.Where(x => x.Provider == "PHONE" && x.ProviderSubjectHash == phoneHash).Select(x => x.MemberId).SingleOrDefault()
            ?? store.Identities.Where(x => x.Provider == "EMAIL" && x.ProviderSubjectHash == emailHash).Select(x => x.MemberId).SingleOrDefault()
            ?? throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        using var actor = CurrentActor.Use(memberId);
        return await store.RunEventWriteAsync($"member-contact:{memberId}", null, async () =>
        {
            var emailIdentity = store.Identities.SingleOrDefault(x => x.Provider == "EMAIL" && x.ProviderSubjectHash == emailHash);
            var phoneIdentity = store.Identities.SingleOrDefault(x => x.Provider == "PHONE" && x.ProviderSubjectHash == phoneHash);
            if (phoneIdentity is null && emailIdentity is null) throw new DomainException("MEMBER_NOT_REGISTERED", 404);
            EnsureNotDeletionPending(memberId);
            if (emailIdentity is not null && (emailIdentity.MemberId != memberId || emailIdentity.Status != "ACTIVE") ||
                phoneIdentity is not null && (phoneIdentity.MemberId != memberId || phoneIdentity.Status != "ACTIVE"))
                throw new DomainException("MEMBER_IDENTITY_ALREADY_REGISTERED", 409);
            if (emailIdentity is null && store.Identities.Any(x => x.MemberId == memberId && x.Provider == "EMAIL" && x.Status == "ACTIVE") ||
                phoneIdentity is null && store.Identities.Any(x => x.MemberId == memberId && x.Provider == "PHONE" && x.Status == "ACTIVE"))
                throw new DomainException("MEMBER_IDENTITY_ALREADY_LINKED", 409);
            var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId)
                ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
            var now = DateTimeOffset.UtcNow;
            var changed = emailIdentity?.VerifiedAt is null || phoneIdentity?.VerifiedAt is null;
            void Link(MemberIdentity? identity, ProtectedIdentity proof)
            {
                if (identity is not null) { identity.VerifiedAt ??= now; return; }
                store.Add(new MemberIdentity { MemberId = memberId, Provider = proof.Provider, ProviderSubjectHash = proof.SubjectHash,
                    ProviderSubjectCiphertext = proof.SubjectCiphertext, DisplayHint = proof.DisplayHint, IsPrimary = false, VerifiedAt = now });
            }
            Link(emailIdentity, identityProtector.ProtectEmail(memberId, request.Email, false));
            Link(phoneIdentity, identityProtector.ProtectPhone(memberId, request.Phone, false, true));
            if (changed)
            {
                store.Add(new AuditEvent
                {
                    ActorType = "MEMBER", ActorId = memberId, Action = "MEMBER_IDENTITIES_VERIFIED",
                    ResourceType = "MEMBER", ResourceId = memberId, CorrelationId = Guid.NewGuid().ToString("N")
                });
            }
            await store.SaveAsync(ct);
            return new MemberLookupResponse(memberId, profile.DisplayName, profile.Status, $"\"{profile.Version}\"", true, true);
        }, ct);
    }

    public async Task<ProfileResponse> UpdateContactAsync(string memberId, MemberContactUpdateRequest request, string idempotencyKey, string? ifMatch, CancellationToken ct, VerifiedLogin? social = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        // The API validates email tokens; phone proofs are validated against the exact number here.
        ProtectedIdentity Protect(MemberContactProof proof)
        {
            if (proof is null || string.IsNullOrWhiteSpace(proof.Value) || string.IsNullOrWhiteSpace(proof.VerificationToken))
                throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403);
            return proof.Provider switch
            {
                "EMAIL" => identityProtector.ProtectEmail(memberId, proof.Value, false),
                "PHONE" when PhoneVerification().ValidateProof(proof.Value, proof.VerificationToken) => identityProtector.ProtectPhone(memberId, proof.Value, false, true),
                "PHONE" => throw new DomainException("PHONE_VERIFICATION_INVALID", 403),
                _ => throw new DomainException("MEMBER_IDENTITY_INVALID")
            };
        }
        var current = social is not null && social.Provider is ("APPLE" or "GOOGLE") && request.Current.Provider == social.Provider
            ? identityProtector.ProtectSubject(memberId, social.Provider, social.Subject)
            : Protect(request.Current);
        var contact = Protect(request.Contact);
        const string scope = "iam.update_contact";
        var requestHash = Hash(scope, current.Provider, current.SubjectHash, contact.Provider, contact.SubjectHash, ifMatch);
        // Serialize contact changes for this member, including registration recovery linking.
        // The unique provider/subject index protects contacts claimed by different members.
        return await store.RunEventWriteAsync($"member-contact:{memberId}", null, async () =>
        {
            EnsureNotDeletionPending(memberId);
            if (!store.Accounts.Any(x => x.MemberId == memberId && x.Status == "ACTIVE")) throw new DomainException("MEMBER_NOT_ACTIVE", 403);
            var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
            var now = DateTimeOffset.UtcNow;
            var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == memberId && x.IdempotencyKey == idempotencyKey);
            if (replay is not null && replay.ExpiresAt > now)
            {
                if (replay.RequestHash != requestHash) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                return WithContactHints(Map(profile));
            }
            var identities = store.Identities.Where(x => x.MemberId == memberId && x.Status == "ACTIVE").ToList();
            if (!identities.Any(x => x.Provider == current.Provider && x.ProviderSubjectHash == current.SubjectHash && x.VerifiedAt != null))
                throw new DomainException("CONTACT_ACCOUNT_MISMATCH", 403);
            EnsureProfileEtag(profile, ifMatch);
            var existing = store.Identities.SingleOrDefault(x => x.Provider == contact.Provider && x.ProviderSubjectHash == contact.SubjectHash);
            if (existing is not null && (existing.MemberId != memberId || existing.Status != "ACTIVE"))
                throw new DomainException("MEMBER_IDENTITY_ALREADY_REGISTERED", 409);
            var target = identities.SingleOrDefault(x => x.Provider == contact.Provider);
            if (existing is not null && existing.Id != target?.Id)
                throw new DomainException("MEMBER_IDENTITY_ALREADY_REGISTERED", 409);
            if (target is null)
            {
                target = new MemberIdentity { MemberId = memberId, Provider = contact.Provider, IsPrimary = false };
                store.Add(target);
            }
            target.ProviderSubjectHash = contact.SubjectHash;
            target.ProviderSubjectCiphertext = contact.SubjectCiphertext;
            target.DisplayHint = contact.DisplayHint;
            target.VerifiedAt = now;
            TouchProfile(profile);
            store.Add(new AuditEvent { ActorType = "MEMBER", ActorId = memberId, Action = "MEMBER_CONTACT_VERIFIED",
                ResourceType = "MEMBER", ResourceId = memberId, CorrelationId = Guid.NewGuid().ToString("N") });
            if (replay is null)
            {
                replay = new IdempotencyRecord { Scope = scope, ActorId = memberId, IdempotencyKey = idempotencyKey };
                store.Add(replay);
            }
            replay.RequestHash = requestHash;
            replay.StatusCode = 200;
            replay.ResponseRef = memberId;
            replay.ExpiresAt = now.AddHours(24);
            await store.SaveAsync(ct);
            return WithContactHints(Map(profile));
        }, ct);
    }

    public async Task<PhoneVerificationStartResponse> StartPhoneVerificationAsync(PhoneVerificationStartRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (string.IsNullOrWhiteSpace(request.Phone)) throw new DomainException("MEMBER_PHONE_INVALID");
        if (string.IsNullOrWhiteSpace(request.Channel)) throw new DomainException("PHONE_VERIFICATION_CHANNEL_INVALID");
        var channel = request.Channel.Trim().ToLowerInvariant();
        if (channel != "sms") throw new DomainException("PHONE_VERIFICATION_CHANNEL_INVALID");
        const string scope = "iam.phone_verification.start";
        const string actor = "ANONYMOUS";
        var phoneHash = identityProtector.PhoneLookupHash(request.Phone);
        var requestHash = Hash(scope, phoneHash, channel);
        var now = DateTimeOffset.UtcNow;
        var claim = await store.ClaimIdempotencyAsync(scope, actor, idempotencyKey, requestHash, now, now.AddMinutes(1), ct);
        if (!claim.Acquired)
        {
            EnsureReplayMatches(claim, requestHash);
            if (claim.StatusCode == 202) return new("PENDING");
            throw ReplayFailure(claim);
        }
        var providerCompleted = false;
        try
        {
            var provider = PhoneVerification();
            await ReservePhoneAttemptAsync(phoneHash, PhoneAttemptLimit.Send, ct);
            await provider.StartAsync(request.Phone, channel, phoneHash, ct);
            providerCompleted = true;
            await store.CompleteIdempotencyAsync(scope, actor, idempotencyKey, requestHash, 202, "PENDING", now.AddHours(24), CancellationToken.None);
            return new("PENDING");
        }
        catch (DomainException ex) when (ex.StatusCode < 500 && ex.StatusCode != 429)
        {
            await store.CompleteIdempotencyAsync(scope, actor, idempotencyKey, requestHash, (short)ex.StatusCode, ex.Code, now.AddHours(24), CancellationToken.None);
            throw;
        }
        catch
        {
            if (!providerCompleted) await store.ReleaseIdempotencyAsync(scope, actor, idempotencyKey, requestHash, CancellationToken.None);
            throw;
        }
    }

    public async Task<PhoneVerificationCheckResponse> CheckPhoneVerificationAsync(PhoneVerificationCheckRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (string.IsNullOrWhiteSpace(request.Phone)) throw new DomainException("MEMBER_PHONE_INVALID");
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length is < 4 or > 10 || request.Code.Any(c => !char.IsAsciiDigit(c)))
            throw new DomainException("PHONE_VERIFICATION_CODE_INVALID");
        const string scope = "iam.phone_verification.check";
        const string actor = "ANONYMOUS";
        var requestHash = identityProtector.PhoneVerificationRequestHash(request.Phone, request.Code);
        var now = DateTimeOffset.UtcNow;
        var claim = await store.ClaimIdempotencyAsync(scope, actor, idempotencyKey, requestHash, now, now.AddMinutes(1), ct);
        if (!claim.Acquired)
        {
            EnsureReplayMatches(claim, requestHash);
            if (claim.StatusCode == 200 && long.TryParse(claim.ResponseRef, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var expiresUnix))
            {
                var restored = PhoneVerification().RestoreProof(request.Phone, DateTimeOffset.FromUnixTimeSeconds(expiresUnix));
                return new(restored.Token, restored.ExpiresAt);
            }
            throw ReplayFailure(claim);
        }
        var providerCompleted = false;
        try
        {
            var provider = PhoneVerification();
            await ReservePhoneAttemptAsync(identityProtector.PhoneLookupHash(request.Phone), PhoneAttemptLimit.Check, ct);
            var proof = await provider.CheckAsync(request.Phone, request.Code, ct);
            providerCompleted = true;
            await store.CompleteIdempotencyAsync(scope, actor, idempotencyKey, requestHash, 200, proof.ExpiresAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), proof.ExpiresAt, CancellationToken.None);
            return new(proof.Token, proof.ExpiresAt);
        }
        catch (DomainException ex) when (ex.StatusCode < 500 && ex.StatusCode != 429)
        {
            await store.CompleteIdempotencyAsync(scope, actor, idempotencyKey, requestHash, (short)ex.StatusCode, ex.Code, now.AddHours(24), CancellationToken.None);
            throw;
        }
        catch
        {
            if (!providerCompleted) await store.ReleaseIdempotencyAsync(scope, actor, idempotencyKey, requestHash, CancellationToken.None);
            throw;
        }
    }

    public Task ProvisionMemberAsync(string memberId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(memberId) || memberId.Length > 64) throw new DomainException("MEMBER_ID_INVALID");
        return store.EnsureMemberAsync(memberId, ct);
    }

    public Task<ProfileResponse> GetOwnProfileAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        return Task.FromResult(WithContactHints(Map(profile)));
    }

    public async Task<ProfileResponse> GetVisibleProfileAsync(string actorId, string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var profile = FindProfile(memberId);
        var self = actorId == memberId;
        var connected = !self && IsConnected(actorId, memberId);
        if ((profile.Visibility == "HIDDEN" || profile.Visibility == "CONNECTED" && !connected) && !self)
            throw new DomainException("PROFILE_NOT_FOUND", 404);
        // Names stay hidden until members connect (a Commit is accepted).
        var mapped = Map(profile);
        if (!self) mapped = mapped with { ProfessionalDetails = null, Offerings = null, MatchingReady = null };
        if (!self && !connected) mapped = mapped with { DisplayName = null };
        // The intent is left out entirely (never null) unless this viewer may see it, so its existence is not revealed.
        if (self || connected && !IsBlocked(actorId, memberId) && FieldAudience(memberId, IntentField) == "CONNECTED")
        {
            var intent = LatestIntent(await store.GetMemberIntentsAsync(memberId, ct, sharingOnly: true));
            if (intent is not null) mapped = mapped with { Intent = intent };
        }
        return mapped;
    }

    public Task<FieldVisibilityPage> GetFieldVisibilityAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureNotDeletionPending(memberId);
        var rows = store.FieldVisibilities.Where(x => x.MemberId == memberId).ToList();
        var items = VisibilityFields.Select(code => ToFieldVisibility(code, rows.SingleOrDefault(x => x.FieldCode == code))).ToArray();
        // One field today, so the page ETag is that field's; each item also carries its own for PUT.
        return Task.FromResult(new FieldVisibilityPage(items, items[0].ETag));
    }

    public async Task<FieldVisibilityResponse> SetFieldVisibilityAsync(string memberId, string fieldCode, FieldVisibilityUpdateRequest request, string? ifMatch, string correlationId, CancellationToken ct)
    {
        if (!VisibilityFields.Contains(fieldCode, StringComparer.Ordinal) || request?.Audience is not ("CONNECTED" or "PRIVATE"))
            throw new DomainException("FIELD_VISIBILITY_INVALID");
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (!long.TryParse(ifMatch.Trim().Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var expectedVersion))
            throw new DomainException("ETAG_MISMATCH", 412);
        EnsureNotDeletionPending(memberId);
        var row = store.FieldVisibilities.SingleOrDefault(x => x.MemberId == memberId && x.FieldCode == fieldCode);
        // No row yet reads as version 0, the ETag GET returns for the default.
        if (expectedVersion != (row?.RowVersion ?? 0)) throw new DomainException("ETAG_MISMATCH", 412);
        var now = DateTimeOffset.UtcNow;
        if (row is null) { row = new ProfileFieldVisibility { MemberId = memberId, FieldCode = fieldCode }; store.Add(row); }
        else if (!store.IsRelational) row.RowVersion++;
        row.Audience = request.Audience; row.UpdatedAt = now;
        AddChange(memberId, "PROFILE", memberId, "UPSERT", new { field_visibility = new { field_code = fieldCode, audience = row.Audience, updated_at = now } });
        store.Add(new AuditEvent
        {
            ActorType = "MEMBER", ActorId = memberId, Action = "PROFILE_FIELD_VISIBILITY_CHANGED", ResourceType = "PROFILE_FIELD_VISIBILITY",
            ResourceId = memberId, CorrelationId = correlationId,
            MetadataJson = JsonSerializer.Serialize(new { field_code = fieldCode, audience = row.Audience }, JsonOptions)
        });
        await store.SaveAsync(ct);
        return ToFieldVisibility(fieldCode, row);
    }

    private const string IntentField = "INTENT";
    private static readonly string[] VisibilityFields = [IntentField];

    private string FieldAudience(string memberId, string fieldCode) =>
        store.FieldVisibilities.Where(x => x.MemberId == memberId && x.FieldCode == fieldCode).Select(x => x.Audience).SingleOrDefault() ?? "CONNECTED";

    private static FieldVisibilityResponse ToFieldVisibility(string fieldCode, ProfileFieldVisibility? row) => row is null
        ? new(fieldCode, "CONNECTED", null, "\"0\"")
        : new(fieldCode, row.Audience, row.UpdatedAt, $"\"{row.RowVersion}\"");

    // The latest live (MATCH_READY, unexpired) intent; what the member is looking for (WANT) comes before what they offer.
    private static MemberIntentSummary? LatestIntent(IReadOnlyList<ExportIntent> intents)
    {
        var now = DateTimeOffset.UtcNow;
        var live = intents.Where(x => x.Status == "MATCH_READY" && x.ExpiresAt > now && !string.IsNullOrWhiteSpace(x.Text))
            .OrderByDescending(x => x.IntentType == "WANT").ThenByDescending(x => x.CreatedAt).FirstOrDefault();
        return live is null ? null : new(live.Text, live.CreatedAt);
    }

    public async Task<ProfileImageUploadResponse> UploadProfileImageAsync(string memberId, Stream content, long contentLength, string declaredContentType, string idempotencyKey, string? ifMatch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (contentLength is <= 0 or > 5 * 1024 * 1024) throw new DomainException("PROFILE_IMAGE_SIZE_INVALID", 413);
        var contentType = declaredContentType.Trim().ToLowerInvariant();
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp")) throw new DomainException("PROFILE_IMAGE_TYPE_INVALID", 415);
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        var imageId = $"img_{Hash("core.profile_image", memberId, idempotencyKey)[..32]}";
        var existing = store.ProfileImages.SingleOrDefault(x => x.ImageId == imageId);
        if (existing is not null)
        {
            if (existing.ContentLength != contentLength || !string.Equals(existing.DeclaredContentType, contentType, StringComparison.Ordinal))
                throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return new(existing.ImageId, existing.Status, $"\"{profile.Version}\"");
        }
        EnsureProfileEtag(profile, ifMatch);

        var blobPath = OriginalImagePath(memberId, imageId);
        await using var buffered = new MemoryStream((int)contentLength);
        await content.CopyToAsync(buffered, ct);
        if (buffered.Length != contentLength) throw new DomainException("PROFILE_IMAGE_SIZE_INVALID", 413);
        var contentSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffered.GetBuffer().AsSpan(0, (int)buffered.Length))).ToLowerInvariant();
        buffered.Position = 0;
        await (profileImageStorage ?? throw new InvalidOperationException("Profile image storage is not configured."))
            .UploadAsync(blobPath, buffered, contentType, ct);
        store.Add(new MemberProfileImage
        {
            ImageId = imageId,
            MemberId = memberId,
            OriginalBlobPath = blobPath,
            DeclaredContentType = contentType,
            ContentLength = contentLength,
            ContentSha256 = contentSha256
        });
        TouchProfile(profile);
        AddOutbox("PROFILE_IMAGE", imageId, "ProfileImageUploaded.v1", new { image_id = imageId, member_id = memberId });
        await store.SaveAsync(ct);
        return new(imageId, "PENDING", $"\"{profile.Version}\"");
    }

    public async Task<ProfileResponse> DeleteProfileImageAsync(string memberId, string idempotencyKey, string? ifMatch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        const string scope = "core.profile_image.delete";
        var requestHash = Hash(scope, memberId);
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == memberId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (!string.Equals(replay.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return WithContactHints(Map(profile));
        }
        EnsureProfileEtag(profile, ifMatch);
        var now = DateTimeOffset.UtcNow;
        var affected = store.ProfileImages.Where(x => x.MemberId == memberId && (x.Id == profile.ProfileImageId || x.Status == "PENDING" || x.Status == "PROCESSING")).ToList();
        foreach (var image in affected.Where(x => x.Status is "PENDING" or "PROCESSING"))
        {
            image.Status = "FAILED";
            image.FailureCode = "PROFILE_IMAGE_REMOVED";
            image.ProcessedAt = now;
            image.UpdatedAt = now;
            if (!store.IsRelational) image.RowVersion++;
        }
        profile.ProfileImageId = null;
        TouchProfile(profile);
        AddOutbox("MEMBER", memberId, "ProfileImageRemoved.v1", new { member_id = memberId, image_ids = affected.Select(x => x.ImageId).ToArray() });
        store.Add(new IdempotencyRecord { Scope = scope, ActorId = memberId, IdempotencyKey = idempotencyKey, RequestHash = requestHash, StatusCode = 200, ExpiresAt = now.AddHours(24) });
        await store.SaveAsync(ct);
        return WithContactHints(Map(profile));
    }

    public async Task<ProfileImageContent> GetVisibleProfileImageAsync(string actorId, string memberId, string size, CancellationToken ct)
    {
        _ = await GetVisibleProfileAsync(actorId, memberId, ct);
        var normalizedSize = size.Trim().ToLowerInvariant();
        var pixels = normalizedSize switch { "thumbnail" => 64, "small" => 256, "large" => 512, _ => throw new DomainException("PROFILE_IMAGE_SIZE_INVALID") };
        var profile = FindProfile(memberId);
        if (profile.ProfileImageId is null) throw new DomainException("PROFILE_IMAGE_NOT_FOUND", 404);
        var image = store.ProfileImages.SingleOrDefault(x => x.Id == profile.ProfileImageId && x.MemberId == memberId && x.Status == "APPROVED")
            ?? throw new DomainException("PROFILE_IMAGE_NOT_FOUND", 404);
        var stream = await (profileImageStorage ?? throw new InvalidOperationException("Profile image storage is not configured."))
            .OpenReadAsync(DerivativeImagePath(memberId, image.ImageId, pixels), ct);
        return new(stream, "image/webp", $"\"{image.RowVersion}\"");
    }

    public async Task<ProfileResponse> UpdateProfileAsync(string memberId, ProfileUpdateRequest request, string? ifMatch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 200) throw new DomainException("PROFILE_INVALID");
        if (request.Visibility is not ("PUBLIC" or "MEMBERS" or "CONNECTED" or "HIDDEN")) throw new DomainException("PROFILE_VISIBILITY_INVALID");
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId);
        if (profile is null)
        {
            if (!string.IsNullOrWhiteSpace(ifMatch)) throw new DomainException("RESOURCE_VERSION_CONFLICT", 409);
            profile = new MemberProfile { MemberId = memberId };
            store.Add(profile);
        }
        else
        {
            if (profile.Status is not ("DRAFT" or "ACTIVE")) throw new DomainException("PROFILE_NOT_EDITABLE", 409);
            var isInitialDraft = profile.Status == "DRAFT" && profile.PublishedAt is null && string.IsNullOrWhiteSpace(profile.DisplayName);
            if (string.IsNullOrWhiteSpace(ifMatch) && !isInitialDraft) throw new DomainException("IF_MATCH_REQUIRED", 428);
            if (!string.IsNullOrWhiteSpace(ifMatch) && !string.Equals(ifMatch.Trim('"'), profile.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                throw new DomainException("RESOURCE_VERSION_CONFLICT", 409);
            if (!store.IsRelational) profile.Version++;
        }
        profile.DisplayName = request.DisplayName.Trim();
        profile.Headline = request.Headline?.Trim();
        profile.Biography = request.ProfessionalSummary?.Trim();
        profile.Sector = request.RoleCategory?.Trim();
        if (request.ProfessionalDetails is { } details)
        {
            ValidateProfessionalDetails(details);
            profile.ProfessionalDetailsJson = JsonSerializer.Serialize(details, JsonOptions);
        }
        if (request.Offerings is { } offerings)
        {
            ValidateOfferings(offerings);
            if (offerings.Any(offer => offer.VentureId is not null))
            {
                var owned = await store.GetActiveVentureIdsAsync(memberId, ct);
                if (offerings.Any(offer => offer.VentureId is not null && !owned.Contains(offer.VentureId, StringComparer.Ordinal)))
                    throw new DomainException("VENTURE_NOT_FOUND", 404);
            }
            profile.OfferingsJson = JsonSerializer.Serialize(offerings.Select(offer => offer with
            {
                Description = string.Join(' ', offer.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            }), JsonOptions);
        }
        profile.Visibility = request.Visibility;
        profile.Status = "ACTIVE";
        profile.CompletenessScore = CalculateCompleteness(profile);
        profile.PublishedAt ??= DateTimeOffset.UtcNow;
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        AddChange(memberId, "PROFILE", memberId, "UPSERT", new { profile.DisplayName, profile.Headline, professional_summary = profile.Biography, role_category = profile.Sector, profile.Visibility, profile.Version });
        AddOutbox("MEMBER", memberId, "MemberProfileChanged.v1", new { member_id = memberId, profile.Version });
        await store.SaveAsync(ct);
        return WithContactHints(Map(profile));
    }

    public Task<IReadOnlyList<IndustryResponse>> GetIndustriesAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<IndustryResponse> industries = store.Sectors
            .Where(x => x.Status == "ACTIVE")
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name)
            .Select(x => new IndustryResponse(x.SectorCode, x.Name, x.SortOrder))
            .ToArray();
        return Task.FromResult(industries);
    }

    public Task<IndustryQuestionnaireResponse> GetIndustryQuestionnaireAsync(string sectorCode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var code = NormalizeSectorCode(sectorCode);
        var sector = store.Sectors.SingleOrDefault(x => x.SectorCode == code && x.Status == "ACTIVE")
            ?? throw new DomainException("INDUSTRY_NOT_FOUND", 404);
        var questionnaire = store.SectorQuestionnaires.SingleOrDefault(x => x.SectorCode == code && x.Status == "ACTIVE")
            ?? throw new DomainException("INDUSTRY_QUESTIONNAIRE_NOT_FOUND", 404);
        var questions = (from membership in store.SectorQuestionnaireQuestions
                         join question in store.ProfileQuestions on membership.ProfileQuestionId equals question.Id
                         where membership.SectorQuestionnaireId == questionnaire.Id
                            && membership.DefinitionVersion == questionnaire.DefinitionVersion
                         orderby membership.SortOrder
                         select new { Question = question, membership.IsRequired, membership.SortOrder })
            .AsEnumerable()
            .Select(x => MapQuestion(x.Question, x.IsRequired, x.SortOrder))
            .ToArray();
        return Task.FromResult(new IndustryQuestionnaireResponse(
            questionnaire.QuestionnaireId,
            questionnaire.DefinitionVersion,
            new IndustryResponse(sector.SectorCode, sector.Name, sector.SortOrder),
            questions));
    }

    public async Task<MemberIndustryQuestionnaireResponse> GetMemberIndustryQuestionnaireAsync(string memberId, CancellationToken ct)
    {
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId)
            ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        var primary = store.MemberSectors.SingleOrDefault(x => x.MemberId == memberId && x.IsPrimary)
            ?? throw new DomainException("INDUSTRY_NOT_SELECTED", 404);
        var definition = await GetIndustryQuestionnaireAsync(primary.SectorCode, ct);
        var questionnaire = store.SectorQuestionnaires.Single(x => x.QuestionnaireId == definition.QuestionnaireId);
        var response = store.QuestionnaireResponses.SingleOrDefault(x =>
            x.MemberId == memberId && x.SectorQuestionnaireId == questionnaire.Id && x.DefinitionVersion == definition.DefinitionVersion);
        if (response is null)
            return new(definition, null, "NOT_STARTED", [], $"\"{profile.Version}\"", null);
        var answerRows = store.QuestionAnswers.Where(x => x.ResponseId == response.Id).ToArray();
        var questionKeys = answerRows.Select(x => x.QuestionId).Distinct().ToArray();
        var questionIds = store.ProfileQuestions.Where(x => questionKeys.Contains(x.Id)).ToDictionary(x => x.Id, x => x.QuestionId);
        var answers = answerRows
            .Select(x =>
            {
                using var value = JsonDocument.Parse(x.AnswerJson);
                return new SavedQuestionAnswerResponse(questionIds[x.QuestionId], value.RootElement.Clone());
            })
            .ToArray();
        return new(definition, response.ResponseId, response.Status, answers, $"\"{profile.Version}\"", $"\"{response.RowVersion}\"");
    }

    public async Task<IndustryQuestionnaireSubmissionResponse> SaveIndustryQuestionnaireAsync(
        string memberId,
        IndustryQuestionnaireSubmitRequest request,
        string idempotencyKey,
        string? ifMatch,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        const string scope = "core.profile.industry_questionnaire";
        var requestHash = Hash(scope, memberId, JsonSerializer.Serialize(request, JsonOptions));
        var now = DateTimeOffset.UtcNow;
        var claim = await store.ClaimIdempotencyAsync(scope, memberId, idempotencyKey, requestHash, now, now.AddMinutes(2), ct);
        if (!claim.Acquired)
        {
            EnsureReplayMatches(claim, requestHash);
            if (claim.StatusCode is null) throw new DomainException("IDEMPOTENT_OPERATION_IN_PROGRESS", 409);
            var existing = store.QuestionnaireResponses.SingleOrDefault(x => x.ResponseId == claim.ResponseRef && x.MemberId == memberId)
                ?? throw new DomainException("IDEMPOTENCY_RESULT_NOT_FOUND", 409);
            var questionnaire = store.SectorQuestionnaires.Single(x => x.Id == existing.SectorQuestionnaireId);
            var profile = store.Profiles.Single(x => x.MemberId == memberId);
            return new(existing.ResponseId, existing.Status, questionnaire.SectorCode, existing.DefinitionVersion,
                $"\"{profile.Version}\"", $"\"{existing.RowVersion}\"", existing.UpdatedAt);
        }
        try
        {
            var result = await SaveIndustryQuestionnaireCoreAsync(memberId, request, ifMatch, ct);
            await store.CompleteIdempotencyAsync(scope, memberId, idempotencyKey, requestHash, 200, result.ResponseId, DateTimeOffset.UtcNow.AddHours(24), ct);
            return result;
        }
        catch
        {
            await store.ReleaseIdempotencyAsync(scope, memberId, idempotencyKey, requestHash, CancellationToken.None);
            throw;
        }
    }

    private async Task<IndustryQuestionnaireSubmissionResponse> SaveIndustryQuestionnaireCoreAsync(
        string memberId,
        IndustryQuestionnaireSubmitRequest request,
        string? ifMatch,
        CancellationToken ct)
    {
        if (request.Status is not ("DRAFT" or "COMPLETED")) throw new DomainException("QUESTIONNAIRE_STATUS_INVALID");
        if (request.Answers is null) throw new DomainException("QUESTIONNAIRE_ANSWERS_REQUIRED");
        EnsureNotDeletionPending(memberId);
        var profile = store.Profiles.SingleOrDefault(x => x.MemberId == memberId)
            ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
        EnsureProfileEtag(profile, ifMatch);

        var code = NormalizeSectorCode(request.SectorCode);
        var sector = store.Sectors.SingleOrDefault(x => x.SectorCode == code && x.Status == "ACTIVE")
            ?? throw new DomainException("INDUSTRY_NOT_FOUND", 404);
        var customName = request.CustomIndustryName?.Trim();
        if (code == "OTHER")
        {
            if (string.IsNullOrWhiteSpace(customName) || customName.Length > 150)
                throw new DomainException("CUSTOM_INDUSTRY_REQUIRED");
        }
        else if (!string.IsNullOrWhiteSpace(customName))
        {
            throw new DomainException("CUSTOM_INDUSTRY_NOT_ALLOWED");
        }

        var selectedIndustries = new List<(string Code, string? CustomName)> { (code, customName) };
        foreach (var additional in request.AdditionalIndustries ?? [])
        {
            var additionalCode = NormalizeSectorCode(additional.Code);
            var additionalCustomName = additional.CustomName?.Trim();
            if (additionalCode == "OTHER")
            {
                if (string.IsNullOrWhiteSpace(additionalCustomName) || additionalCustomName.Length > 150)
                    throw new DomainException("CUSTOM_INDUSTRY_REQUIRED");
            }
            else if (!string.IsNullOrWhiteSpace(additionalCustomName))
            {
                throw new DomainException("CUSTOM_INDUSTRY_NOT_ALLOWED");
            }
            selectedIndustries.Add((additionalCode, additionalCustomName));
        }
        if (selectedIndustries.Count > 3 || selectedIndustries.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != selectedIndustries.Count)
            throw new DomainException("INDUSTRY_SELECTION_INVALID");
        var selectedCodes = selectedIndustries.Select(x => x.Code).ToArray();
        if (store.Sectors.Count(x => selectedCodes.Contains(x.SectorCode) && x.Status == "ACTIVE") != selectedCodes.Length)
            throw new DomainException("INDUSTRY_NOT_FOUND", 404);

        var questionnaire = store.SectorQuestionnaires.SingleOrDefault(x => x.SectorCode == code && x.Status == "ACTIVE")
            ?? throw new DomainException("INDUSTRY_QUESTIONNAIRE_NOT_FOUND", 404);
        if (request.DefinitionVersion != questionnaire.DefinitionVersion)
            throw new DomainException("QUESTIONNAIRE_VERSION_CONFLICT", 409)
            {
                Details = new { current_definition_version = questionnaire.DefinitionVersion }
            };

        var questions = (from membership in store.SectorQuestionnaireQuestions
                         join question in store.ProfileQuestions on membership.ProfileQuestionId equals question.Id
                         where membership.SectorQuestionnaireId == questionnaire.Id
                            && membership.DefinitionVersion == questionnaire.DefinitionVersion
                         select new { Question = question, membership.IsRequired })
            .AsEnumerable()
            .ToDictionary(x => x.Question.QuestionId, x => (x.Question, x.IsRequired), StringComparer.Ordinal);
        var duplicate = request.Answers.GroupBy(x => x.QuestionId, StringComparer.Ordinal).FirstOrDefault(x => x.Count() > 1);
        if (duplicate is not null) throw new DomainException("QUESTION_ANSWER_DUPLICATE");
        foreach (var answer in request.Answers)
        {
            if (!questions.TryGetValue(answer.QuestionId, out var configuredQuestion))
                throw new DomainException("QUESTION_NOT_IN_QUESTIONNAIRE");
            ValidateAnswer(configuredQuestion.Question, answer.Value);
        }
        if (request.Status == "COMPLETED")
        {
            var answered = request.Answers.Select(x => x.QuestionId).ToHashSet(StringComparer.Ordinal);
            if (questions.Values.Any(x => x.IsRequired && !answered.Contains(x.Question.QuestionId)))
                throw new DomainException("QUESTIONNAIRE_REQUIRED_ANSWER_MISSING");
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var previous in store.QuestionnaireResponses.Where(x => x.MemberId == memberId && x.SectorQuestionnaireId != questionnaire.Id && x.Status != "SUPERSEDED"))
        {
            previous.Status = "SUPERSEDED";
            previous.UpdatedAt = now;
            if (!store.IsRelational) previous.RowVersion++;
        }

        foreach (var deselected in store.MemberSectors.Where(x => x.MemberId == memberId && !selectedCodes.Contains(x.SectorCode)).ToArray())
            store.Remove(deselected);
        foreach (var selection in selectedIndustries)
        {
            var memberSector = store.MemberSectors.SingleOrDefault(x => x.MemberId == memberId && x.SectorCode == selection.Code);
            if (memberSector is null)
            {
                memberSector = new MemberSector { MemberId = memberId, SectorCode = selection.Code };
                store.Add(memberSector);
            }
            memberSector.IsPrimary = selection.Code == code;
            memberSector.CustomSectorName = selection.CustomName;
        }

        var response = store.QuestionnaireResponses.SingleOrDefault(x =>
            x.MemberId == memberId && x.SectorQuestionnaireId == questionnaire.Id && x.DefinitionVersion == questionnaire.DefinitionVersion);
        if (response is null)
        {
            response = new MemberQuestionnaireResponse
            {
                ResponseId = $"qr_{Hash("questionnaire.response", memberId, questionnaire.QuestionnaireId, questionnaire.DefinitionVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))[..32]}",
                MemberId = memberId,
                SectorQuestionnaireId = questionnaire.Id,
                DefinitionVersion = questionnaire.DefinitionVersion,
                CreatedAt = now
            };
            store.Add(response);
        }
        else
        {
            foreach (var oldAnswer in store.QuestionAnswers.Where(x => x.ResponseId == response.Id).ToArray()) store.Remove(oldAnswer);
            if (!store.IsRelational) response.RowVersion++;
        }
        response.Status = request.Status;
        response.CompletedAt = request.Status == "COMPLETED" ? now : null;
        response.UpdatedAt = now;

        foreach (var submitted in request.Answers)
        {
            var question = questions[submitted.QuestionId].Question;
            store.Add(new MemberQuestionAnswer
            {
                AnswerId = $"qa_{Hash("questionnaire.answer", response.ResponseId, question.QuestionId)[..32]}",
                Response = response,
                QuestionId = question.Id,
                AnswerJson = submitted.Value.GetRawText(),
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        TouchProfile(profile);
        AddChange(memberId, "PROFILE", memberId, "UPSERT", new { primary_industry = code, questionnaire_status = response.Status, profile.Version });
        AddOutbox("MEMBER", memberId, "MemberIndustryQuestionnaireChanged.v1", new
        {
            member_id = memberId,
            sector_code = code,
            questionnaire_id = questionnaire.QuestionnaireId,
            definition_version = questionnaire.DefinitionVersion,
            response_status = response.Status,
            matching_features = BuildMatchingFeatures(questions.ToDictionary(x => x.Key, x => x.Value.Question, StringComparer.Ordinal), request.Answers)
        });
        await store.SaveAsync(ct);
        return new(response.ResponseId, response.Status, sector.SectorCode, response.DefinitionVersion,
            $"\"{profile.Version}\"", $"\"{response.RowVersion}\"", response.UpdatedAt);
    }

    // Own-profile routes only: adds the masked hints stored at registration. Never call this for another member's profile.
    private ProfileResponse WithContactHints(ProfileResponse profile)
    {
        var hints = store.Identities
            .Where(x => x.MemberId == profile.MemberId && x.Status == "ACTIVE")
            .OrderByDescending(x => x.IsPrimary)
            .Select(x => new { x.Provider, x.DisplayHint, x.VerifiedAt, x.ProviderEmailHash })
            .ToList();
        var email = hints.FirstOrDefault(x => x.Provider == "EMAIL")
            ?? hints.FirstOrDefault(x => x.Provider is "GOOGLE" or "APPLE" && x.ProviderEmailHash != null && x.VerifiedAt.HasValue);
        return profile with
        {
            EmailHint = email?.DisplayHint,
            PhoneHint = hints.FirstOrDefault(x => x.Provider == "PHONE")?.DisplayHint,
            EmailVerified = email?.VerifiedAt != null,
            PhoneVerified = hints.Any(x => x.Provider == "PHONE" && x.VerifiedAt.HasValue)
        };
    }

    private void EnsureProfileEtag(MemberProfile profile, string? ifMatch)
    {
        var isInitialDraft = profile.Status == "DRAFT" && profile.PublishedAt is null && string.IsNullOrWhiteSpace(profile.DisplayName);
        if (string.IsNullOrWhiteSpace(ifMatch) && !isInitialDraft) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (!string.IsNullOrWhiteSpace(ifMatch) && !string.Equals(ifMatch.Trim('"'), profile.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
            throw new DomainException("RESOURCE_VERSION_CONFLICT", 409);
    }

    private void TouchProfile(MemberProfile profile)
    {
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        if (!store.IsRelational) profile.Version++;
    }

    public Task<ActiveConsentPolicyResponse> GetActiveConsentPolicyAsync(string memberId, string purposeCode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var purpose = purposeCode.Trim().ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;
        // Same rule RecordConsentAsync uses to accept a policy version.
        var policy = store.ConsentPolicies
            .Where(x => x.PurposeCode == purpose && x.EffectiveFrom <= now && (x.RetiredAt == null || x.RetiredAt > now))
            .OrderByDescending(x => x.EffectiveFrom)
            .FirstOrDefault() ?? throw new DomainException("CONSENT_POLICY_NOT_ACTIVE", 404);
        var decision = store.Consents
            .Where(x => x.MemberId == memberId && x.PolicyId == policy.PolicyId)
            .OrderByDescending(x => x.CapturedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();
        return Task.FromResult(new ActiveConsentPolicyResponse(
            policy.PolicyId, policy.PurposeCode, policy.Version, policy.Locale, policy.ContentHash,
            policy.EffectiveFrom, decision?.Decision, decision?.CapturedAt));
    }

    public async Task<ConsentResponse> RecordConsentAsync(string memberId, ConsentRequest request, CancellationToken ct)
    {
        if (request.Decision is not ("GRANTED" or "WITHDRAWN" or "DENIED") || string.IsNullOrWhiteSpace(request.PurposeCode))
            throw new DomainException("CONSENT_INVALID");
        if (request.CaptureChannel is not ("MOBILE" or "WEB_ADMIN" or "SUPPORT")) throw new DomainException("CONSENT_CAPTURE_CHANNEL_INVALID");
        // Withdrawing stays possible after a deletion request; granting doesn't.
        if (request.Decision == "GRANTED") EnsureNotDeletionPending(memberId);
        var now = DateTimeOffset.UtcNow;
        var policy = store.ConsentPolicies.Where(x => x.PurposeCode == request.PurposeCode && x.Version == request.PolicyVersion && x.EffectiveFrom <= now && (x.RetiredAt == null || x.RetiredAt > now)).OrderByDescending(x => x.EffectiveFrom).FirstOrDefault()
            ?? throw new DomainException("CONSENT_POLICY_NOT_ACTIVE", 409);
        var row = new MemberConsent { MemberId = memberId, PolicyId = policy.PolicyId, Decision = request.Decision, CaptureChannel = request.CaptureChannel, EvidenceJson = request.Evidence is null ? null : JsonSerializer.Serialize(request.Evidence, JsonOptions), WithdrawnAt = request.Decision == "WITHDRAWN" ? now : null };
        store.Add(row);
        if (request.PurposeCode == "LIVE_MODE" && request.Decision != "GRANTED")
            foreach (var session in store.LiveSessions.Where(x => x.MemberId == memberId && x.Status == "ACTIVE").ToArray())
                DisableSession(session);
        if (request.PurposeCode is "MATCH" or "MATCHING" && request.Decision != "GRANTED")
        {
            var pref = store.LivePreferences.SingleOrDefault(x => x.MemberId == memberId);
            if (pref is not null) { pref.GeneralUntil = null; pref.GeneralShareId = null; pref.UpdatedAt = now; }
        }
        AddChange(memberId, "CONSENT", request.PurposeCode, "UPSERT", new { request.PurposeCode, request.PolicyVersion, request.Decision, row.CapturedAt });
        AddOutbox("MEMBER", memberId, "MemberConsentChanged.v1", new { member_id = memberId, purpose_code = request.PurposeCode, decision = request.Decision });
        await store.SaveAsync(ct);
        return new(row.Id, row.PolicyId, request.PurposeCode, request.PolicyVersion, request.Decision, row.CapturedAt, row.WithdrawnAt);
    }

    public Task<IReadOnlyList<EventResponse>> GetEventsAsync(string? memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var community = memberId is null ? null : MemberCommunity(memberId);
        var events = store.Events.Where(x => (x.Status == "PUBLISHED" || x.Status == "ACTIVE") &&
            (community == null || x.CommunityId == community)).OrderBy(x => x.StartsAt).ToArray();
        return Task.FromResult(MapMemberEvents(events, memberId, DateTimeOffset.UtcNow));
    }

    public Task<EventHistoryPage> PageEventHistoryAsync(string memberId, string? cursor, int? limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var community = EventHistoryCommunity(memberId);
        var now = DateTimeOffset.UtcNow;
        var scope = AdminService.PageScope("member-event-history", community, memberId);
        var after = AdminService.ParseCursor(cursor, scope);
        var size = AdminService.PageSize(limit);
        var query = MemberEventHistory(memberId, community, now).Select(x => new
        {
            Event = x,
            HistoryAt = x.Status == "CANCELLED" ? x.UpdatedAt : x.EndsAt
        });
        if (after is not null)
            query = query.Where(x => x.HistoryAt < after.Time ||
                (x.HistoryAt == after.Time && string.Compare(x.Event.EventId, after.Id) < 0));
        var rows = query.OrderByDescending(x => x.HistoryAt).ThenByDescending(x => x.Event.EventId).Take(size + 1).ToArray();
        var mapped = MapMemberEvents(rows.Take(size).Select(x => x.Event).ToArray(), memberId, now, history: true).ToDictionary(x => x.EventId);
        var page = AdminService.BuildPage(rows, size, scope, x => x.HistoryAt, x => x.Event.EventId, x => mapped[x.Event.EventId]);
        return Task.FromResult(new EventHistoryPage(page.Items, page.NextCursor));
    }

    public Task<EventResponse> GetEventHistoryAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var community = EventHistoryCommunity(memberId);
        var now = DateTimeOffset.UtcNow;
        var row = MemberEventHistory(memberId, community, now).SingleOrDefault(x => x.EventId == eventId)
            ?? throw new DomainException("EVENT_NOT_FOUND", 404);
        return Task.FromResult(MapMemberEvents([row], memberId, now, history: true)[0]);
    }

    private string EventHistoryCommunity(string memberId) => store.Accounts
        .Where(x => x.MemberId == memberId && x.Status == "ACTIVE" && x.DeletedAt == null)
        .Select(x => x.CommunityId).SingleOrDefault() ?? throw new DomainException("MEMBER_NOT_FOUND", 404);

    private IQueryable<EventRecord> MemberEventHistory(string memberId, string community, DateTimeOffset now) =>
        store.Events.Where(x => x.CommunityId == community &&
            (x.Status == "COMPLETED" || x.Status == "CANCELLED" ||
                ((x.Status == "PUBLISHED" || x.Status == "ACTIVE") && x.EndsAt <= now)) &&
            store.Registrations.Any(r => r.EventId == x.EventId && r.MemberId == memberId &&
                (r.Status == "REGISTERED" || r.Status == "CHECKED_IN" ||
                    (x.Status == "CANCELLED" && r.Status == "INVITED"))));

    private IReadOnlyList<EventResponse> MapMemberEvents(EventRecord[] events, string? memberId, DateTimeOffset now, bool history = false)
    {
        if (events.Length == 0) return [];
        var eventIds = events.Select(x => x.EventId).ToArray();

        var liveCounts = history ? new Dictionary<string, int>() : store.LiveSessions
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ACTIVE" && x.ActiveUntil > now)
            .Select(x => x.EventId)
            .ToList()
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var attendeeCounts = store.Registrations
            .Where(x => eventIds.Contains(x.EventId) && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"))
            .Select(x => x.EventId)
            .ToList()
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var venueIds = events.Where(x => x.VenueId != null).Select(x => x.VenueId!).Distinct().ToArray();
        var venueNames = store.Venues.Where(x => venueIds.Contains(x.VenueId)).ToDictionary(x => x.VenueId, x => x.Name);
        var packageIds = events.Select(x => x.VenuePackageId).OfType<string>().Distinct().ToArray();
        var packageNames = store.VenuePackages.Where(x => packageIds.Contains(x.VenuePackageId)).ToDictionary(x => x.VenuePackageId, x => x.Name);

        var matchingPolicies = store.MatchingPolicies
            .Where(x => eventIds.Contains(x.EventId) && x.Status == "ACTIVE")
            .OrderByDescending(x => x.PolicyVersion)
            .ToList()
            .GroupBy(x => x.EventId)
            .ToDictionary(x => x.Key, x => x.First());

        Dictionary<string, (string Status, long Version)>? registrationStatuses = memberId is null ? null : store.Registrations
            .Where(x => eventIds.Contains(x.EventId) && x.MemberId == memberId)
            .ToDictionary(x => x.EventId, x => (x.Status, x.RowVersion));

        IReadOnlyList<EventResponse> result = events
            .Select(x =>
            {
                var registration = registrationStatuses is null ? default : registrationStatuses.GetValueOrDefault(x.EventId);
                var response = Map(
                    x,
                    matchingPolicies.GetValueOrDefault(x.EventId)?.CheckInRequired ?? false,
                    x.VenueId is not null ? venueNames.GetValueOrDefault(x.VenueId) : null,
                    attendeeCounts.GetValueOrDefault(x.EventId, 0),
                    liveCounts.GetValueOrDefault(x.EventId, 0),
                    memberId is null ? null : registration.Status is "REGISTERED" or "CHECKED_IN",
                    registration.Status,
                    registration.Status is null ? null : $"\"{registration.Version}\"",
                    x.VenuePackageId is null ? null : packageNames.GetValueOrDefault(x.VenuePackageId));
                return history ? response with
                {
                    Status = x.Status == "CANCELLED" ? "CANCELLED" : "COMPLETED",
                    CancellationReason = x.Status == "CANCELLED" ? x.CancellationReason : null,
                    HistoryAt = x.Status == "CANCELLED" ? x.UpdatedAt : x.EndsAt,
                    LiveCount = 0,
                    RemainingSeats = null,
                    RegistrationETag = null
                } : response;
            })
            .ToArray();
        return result;
    }

    public async Task<IReadOnlyList<VenueResponse>> GetVenuesAsync(string memberId, CancellationToken ct)
    {
        var community = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
        var events = await GetEventsAsync(memberId, ct);
        var now = DateTimeOffset.UtcNow;
        return store.Venues
            .Where(x => x.Status == "ACTIVE" && (x.CommunityId == community || x.Availability == "PLATFORM"))
            .OrderBy(x => x.Name)
            .ToList()
            .Select(v =>
            {
                var here = VenueEvents(events, v.VenueId, now);
                var next = here.FirstOrDefault(e => e.StartsAt > now);
                return new VenueResponse(v.VenueId, v.Name, v.City, v.Region, v.CountryCode, MembersHereNow(here, now), here.Count(e => e.StartsAt > now), next, AdminEventService.MapPublicVenueDetails(v));
            })
            .ToArray();
    }

    public async Task<VenueDetailResponse> GetVenueAsync(string memberId, string venueId, CancellationToken ct)
    {
        var community = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
        var venue = store.Venues.SingleOrDefault(x => x.VenueId == venueId && x.Status == "ACTIVE" && (x.CommunityId == community || x.Availability == "PLATFORM" || store.Events.Any(e => e.VenueId == venueId && e.CommunityId == community && (e.Status == "PUBLISHED" || e.Status == "ACTIVE") && e.EndsAt > DateTimeOffset.UtcNow)))
            ?? throw new DomainException("VENUE_NOT_FOUND", 404);
        var now = DateTimeOffset.UtcNow;
        var here = VenueEvents(await GetEventsAsync(memberId, ct), venue.VenueId, now);
        return new VenueDetailResponse(venue.VenueId, venue.Name, venue.City, venue.Region, venue.CountryCode, MembersHereNow(here, now), here, AdminEventService.MapPublicVenueDetails(venue));
    }

    // The Updates feed: Commits waiting for an answer, then connections from the last 30 days (newest
    // first), then events in the member's community that haven't ended (soonest first). Blocked and
    // deleted members are left out. Computed on each request; nothing is stored.
    public async Task<IReadOnlyList<MemberUpdateResponse>> GetUpdatesAsync(string memberId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var commits = (await GetIncomingCommitsAsync(memberId, null, ct))
            .Select(x => new MemberUpdateResponse("commit_" + x.RequestId, "COMMIT_RECEIVED", x.CreatedAt, "Someone wants to meet you",
                Join(x.Sender.Headline, x.Event?.Name), EventId: x.ContextId, RequestId: x.RequestId));

        var since = now.AddDays(-30);
        var connections = store.Connections
            .Where(x => x.Status == "ACTIVE" && (x.MemberLowId == memberId || x.MemberHighId == memberId) && x.ConnectedAt >= since)
            .OrderByDescending(x => x.ConnectedAt).Take(20).ToArray();
        var others = connections.Select(x => OtherMember(x, memberId)).ToArray();
        var blocked = BlockedAmong(memberId, others);
        var profiles = ActiveProfiles(others);
        var connectionIds = connections.Select(x => x.ConnectionId).ToArray();
        var conversations = store.Conversations.Where(x => connectionIds.Contains(x.ConnectionId)).ToDictionary(x => x.ConnectionId, x => x.ConversationId);
        var connected = connections
            .Where(x => !blocked.Contains(OtherMember(x, memberId)) && profiles.ContainsKey(OtherMember(x, memberId)))
            .Select(x =>
            {
                var other = profiles[OtherMember(x, memberId)];
                return new MemberUpdateResponse("connected_" + x.ConnectionId, "CONNECTED", x.ConnectedAt, other.DisplayName, other.Headline ?? "In your network",
                    MemberId: other.MemberId, ConversationId: conversations.GetValueOrDefault(x.ConnectionId));
            });

        var events = (await GetEventsAsync(memberId, ct))
            .Where(e => e.EndsAt > now)
            .OrderBy(e => e.StartsAt)
            .Select(e => new MemberUpdateResponse("event_" + e.EventId, e.StartsAt <= now ? "EVENT_NOW" : "EVENT_UPCOMING", e.StartsAt, e.Name,
                Join(e.Venue, e.IsRegistered == true ? "Registered" : "Open for registration", e.AttendeeCount > 0 ? $"{e.AttendeeCount:N0} going" : null),
                EventId: e.EventId));

        return commits.Concat(connected).Concat(events).ToArray();
    }

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
        return text.Length == 0 ? null : text;
    }

    // A venue's events that haven't ended, soonest first (happening now leads).
    private static EventResponse[] VenueEvents(IReadOnlyList<EventResponse> events, string venueId, DateTimeOffset now) =>
        events.Where(e => e.VenueId == venueId && e.EndsAt > now).OrderBy(e => e.StartsAt).ToArray();

    // Members live at the venue right now: live sessions at its events under way.
    private static int MembersHereNow(IEnumerable<EventResponse> events, DateTimeOffset now) =>
        events.Where(e => e.StartsAt <= now).Sum(e => e.LiveCount);

    public Task<EventAttendeesResponse> GetEventAttendeesAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = FindEventFor(memberId, eventId);
        string[] attending = ["REGISTERED", "CHECKED_IN"];
        if (!store.Registrations.Any(x => x.EventId == eventId && x.MemberId == memberId && attending.Contains(x.Status)))
            throw new DomainException("EVENT_REGISTRATION_REQUIRED", 403);

        var registrations = store.Registrations
            .Where(x => x.EventId == eventId && x.MemberId != memberId && attending.Contains(x.Status))
            .OrderBy(x => x.RegisteredAt)
            .Select(x => new { x.MemberId, x.RegisteredAt })
            .ToList();
        var ids = registrations.Select(x => x.MemberId).ToArray();
        var blocked = store.Blocks
            .Where(x => x.RemovedAt == null && ((x.BlockerMemberId == memberId && ids.Contains(x.BlockedMemberId)) || (x.BlockedMemberId == memberId && ids.Contains(x.BlockerMemberId))))
            .Select(x => x.BlockerMemberId == memberId ? x.BlockedMemberId : x.BlockerMemberId)
            .ToHashSet();
        var profiles = ActiveProfileRows
            .Where(x => ids.Contains(x.MemberId) && x.Visibility != "HIDDEN")
            .ToDictionary(x => x.MemberId);

        var visible = registrations
            .Where(x => !blocked.Contains(x.MemberId) && profiles.ContainsKey(x.MemberId))
            .Select(x => profiles[x.MemberId])
            .Select(p => new EventAttendeeResponse(p.MemberId, p.Headline, p.Sector))
            .ToList();
        return Task.FromResult(new EventAttendeesResponse(visible.Take(50).ToArray(), visible.Count));
    }

    public async Task<RegistrationResponse> RegisterAsync(string memberId, string eventId, CancellationToken ct)
    {
        var evt = FindEventFor(memberId, eventId);
        EnsureNotDeletionPending(memberId);
        if (evt.Origin == "MEMBER" && MemberCommunity(memberId) != evt.CommunityId) throw new DomainException("EVENT_NOT_FOUND", 404);
        if (evt.Origin == "MEMBER" && evt.EndsAt <= DateTimeOffset.UtcNow) throw new DomainException("EVENT_NOT_AVAILABLE", 409);
        var row = store.Registrations.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId);
        if (row?.Status is "REGISTERED" or "CHECKED_IN")
        {
            return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
        }
        var confirmed = store.Registrations.Count(x => x.EventId == eventId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"));
        if (evt.Capacity is { } capacity && confirmed >= capacity) throw new DomainException("EVENT_CAPACITY_EXCEEDED", 409);
        if (row is null) { row = new EventRegistration { EventId = eventId, MemberId = memberId }; store.Add(row); }
        else { row.Status = "REGISTERED"; row.RegisteredAt = DateTimeOffset.UtcNow; row.UpdatedAt = DateTimeOffset.UtcNow; }
        store.Add(new SyncChange { CommunityId = evt.CommunityId, MemberScopeId = memberId, ResourceType = "EVENT_REGISTRATION", ResourceId = eventId, PayloadJson = JsonSerializer.Serialize(new { event_id = eventId, status = row.Status }, JsonOptions) });
        AddOutbox("EVENT_REGISTRATION", AggregateKey(eventId, memberId), "EventRegistrationChanged.v1", new { event_id = eventId, member_id = memberId, status = row.Status });
        await store.SaveAsync(ct);
        return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
    }

    // The member scans the venue QR code. A repeat scan returns the same check-in, even after the window closes.
    public async Task<RegistrationResponse> CheckInAsync(string memberId, string eventId, EventCheckInRequest request, CancellationToken ct)
    {
        var evt = FindEventFor(memberId, eventId);
        EnsureNotDeletionPending(memberId);
        var expected = System.Text.Encoding.UTF8.GetBytes(identityProtector.EventCheckInToken(evt.EventId));
        var token = request.Token?.Trim() ?? "";
        var given = System.Text.Encoding.UTF8.GetBytes(token);
        var valid = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, given)
            || (token.StartsWith("deferred:", StringComparison.Ordinal)
                && identityProtector.ResolveDeferredCheckInEventId(token["deferred:".Length..]) == evt.EventId);
        if (!valid) throw new DomainException("CHECK_IN_TOKEN_INVALID");
        var row = store.Registrations.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"))
            ?? throw new DomainException("EVENT_REGISTRATION_REQUIRED", 403);
        if (row.Status == "CHECKED_IN") return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
        var now = DateTimeOffset.UtcNow;
        if (now < EventCheckIn.OpensAt(evt)) throw new DomainException("CHECK_IN_NOT_OPEN", 409);
        if (evt.EndsAt <= now) throw new DomainException("CHECK_IN_CLOSED", 409);
        AdminEventService.MarkCheckedIn(store, evt, row);
        await store.SaveAsync(ct);
        return new(row.EventId, row.MemberId, row.Status, row.RegisteredAt, row.CheckedInAt);
    }

    public async Task<PrimaryIntentStatus> PrimaryIntentAsync(string memberId, CancellationToken ct) =>
        (await store.ReadIntentAsync(memberId, null, ct)).Primary;

    private async Task RequireIntentAsync(string memberId, string? eventId, CancellationToken ct)
    {
        var (primary, eventReady) = await store.ReadIntentAsync(memberId, eventId, ct);
        if (primary.Status != "READY")
            throw new DomainException(primary.Status == "MISSING" ? "PRIMARY_INTENT_REQUIRED" : "PRIMARY_INTENT_NOT_READY", 409);
        if (eventId is not null && !eventReady) throw new DomainException("EVENT_INTENT_NOT_READY", 409);
    }

    public async Task RemovePrimaryIntentAsync(string memberId, string version, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(version)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        if (LiveStatus(memberId) is { GeneralUntil: not null } or { Sessions.Length: > 0 })
            throw new DomainException("STOP_LIVE_FIRST", 409);
        if (!await store.RemovePrimaryIntentAsync(memberId, version, ct)) throw new DomainException("ETAG_MISMATCH", 412);
    }

    public async Task RetryScoringAsync(string memberId, CancellationToken ct)
    {
        await RequireIntentAsync(memberId, null, ct);
        if (!await store.RetryScoringAsync(memberId, ct)) throw new DomainException("SCI_RETRY_NOT_AVAILABLE", 409);
    }

    public LiveStatusResponse LiveStatus(string memberId)
    {
        var now = DateTimeOffset.UtcNow;
        var pref = store.LivePreferences.SingleOrDefault(x => x.MemberId == memberId);
        var paused = pref?.Paused ?? false;
        var sessions = (from s in store.LiveSessions
                        join e in store.Events on s.EventId equals e.EventId
                        where s.MemberId == memberId && s.Status == "ACTIVE" && s.ActiveUntil > now &&
                            e.LiveModeEnabled && e.Status == "ACTIVE" && e.StartsAt <= now && e.EndsAt > now
                        orderby s.StartedAt descending
                        select s).ToArray();
        var general = pref?.GeneralUntil;
        return new(paused, pref?.CommitFrom ?? "fits",
            !paused && general > now ? general : null,
            paused ? [] : sessions.Select(x => Map(x)).ToArray(), $"\"{pref?.RowVersion ?? 0}\"", now, pref?.PrivacyInitialized ?? false,
            !paused && general > now ? pref?.GeneralShareId : null);
    }

    private LivePreference PreferenceForWrite(string memberId, string version)
    {
        if (string.IsNullOrWhiteSpace(version)) throw new DomainException("IF_MATCH_REQUIRED", 428);
        var pref = store.LivePreferences.SingleOrDefault(x => x.MemberId == memberId);
        if (version != $"\"{pref?.RowVersion ?? 0}\"") throw new DomainException("ETAG_MISMATCH", 412);
        if (pref is null) { pref = new LivePreference { MemberId = memberId }; store.Add(pref); }
        else if (!store.IsRelational) pref.RowVersion++;
        pref.UpdatedAt = DateTimeOffset.UtcNow;
        return pref;
    }

    public async Task<LiveStatusResponse> SetLivePreferenceAsync(string memberId, LivePreferenceUpdate body, string version, CancellationToken ct)
    {
        if (body.CommitFrom is not ("fits" or "above70" or "sci")) throw new DomainException("INVALID_COMMIT_POLICY");
        if (!body.Paused) EnsureNotDeletionPending(memberId);
        var pref = PreferenceForWrite(memberId, version);
        pref.Paused = body.Paused;
        pref.PrivacyInitialized = true;
        pref.CommitFrom = body.CommitFrom;
        if (pref.Paused)
        {
            pref.GeneralShareId = null;
            pref.GeneralUntil = null;
            foreach (var session in store.LiveSessions.Where(x => x.MemberId == memberId && x.Status == "ACTIVE").ToArray())
                DisableSession(session);
        }
        await store.SaveAsync(ct);
        return LiveStatus(memberId);
    }

    public async Task<LiveStatusResponse> ShareIntentAsync(string memberId, ShareIntentRequest body, string version, CancellationToken ct)
    {
        EnsureNotDeletionPending(memberId);
        var pref = PreferenceForWrite(memberId, version);
        if (pref.Paused) throw new DomainException("VISIBILITY_PAUSED", 409);
        if (!HasConsent(memberId, "MATCHING") && !HasConsent(memberId, "MATCH"))
            throw new DomainException("MATCHING_CONSENT_REQUIRED", 403);
        await RequireIntentAsync(memberId, null, ct);
        var readyUntil = await store.ReadyUntilAsync(memberId, body.IntentId, ct);
        if (readyUntil is null || body.Until <= DateTimeOffset.UtcNow) throw new DomainException("INTENT_NOT_READY", 409);
        if (body.ShareId is not null && !Guid.TryParseExact(body.ShareId, "D", out _))
            throw new DomainException("SHARE_ID_INVALID");
        var now = DateTimeOffset.UtcNow;
        if (body.Until > now.AddHours(2)) throw new DomainException("LIVE_MODE_DURATION_INVALID");
        if (pref.GeneralUntil is null || pref.GeneralUntil <= now || pref.GeneralShareId is null)
        {
            pref.GeneralShareId = body.ShareId ?? Guid.NewGuid().ToString("D");
            pref.GeneralUntil = body.Until;
        }
        else if (body.ShareId is not null && pref.GeneralShareId != body.ShareId)
            throw new DomainException("SHARING_CHANGED", 409);
        pref.GeneralUntil = Min(pref.GeneralUntil.Value, Min(readyUntil.Value, body.Until));
        await store.SaveAsync(ct);
        return LiveStatus(memberId);
    }

    public async Task<LiveModeResponse> StartLiveModeAsync(string memberId, string eventId, LiveModeRequest request, CancellationToken ct)
    {
        await store.LockEventResourceAsync(eventId, ct);
        var evt = FindEventFor(memberId, eventId);
        if (request.DurationMinutes is < 5 or > 120) throw new DomainException("LIVE_MODE_DURATION_INVALID");
        if (store.LivePreferences.Any(x => x.MemberId == memberId && x.Paused)) throw new DomainException("VISIBILITY_PAUSED", 409);
        if (store.LiveSessions.Any(x => x.EventId != eventId && x.MemberId == memberId && x.Status == "ACTIVE" && x.ActiveUntil > DateTimeOffset.UtcNow))
            throw new DomainException("ANOTHER_EVENT_LIVE", 409);
        // Mirror event.enforce_live_mode_session_consent so callers get a specific code, not RESOURCE_STATE_CONFLICT.
        var account = store.Accounts.SingleOrDefault(x => x.MemberId == memberId);
        if (account is not null && (account.Status != "ACTIVE" || account.DeletedAt is not null)) throw new DomainException("MEMBER_NOT_ACTIVE", 403);
        if (!store.Registrations.Any(x => x.EventId == eventId && x.MemberId == memberId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN")))
            throw new DomainException("EVENT_REGISTRATION_REQUIRED", 403);
        if (!HasConsent(memberId, "LIVE_MODE")) throw new DomainException("LIVE_MODE_CONSENT_REQUIRED", 403);
        var now = DateTimeOffset.UtcNow;
        if (now < evt.StartsAt || evt.EndsAt <= now) throw new DomainException("EVENT_NOT_LIVE", 409);
        if (!evt.LiveModeEnabled) throw new DomainException("LIVE_MODE_DISABLED", 409);
        var consent = LatestGrantedConsent(memberId, "LIVE_MODE") ?? throw new DomainException("LIVE_MODE_CONSENT_REQUIRED", 403);
        await RequireIntentAsync(memberId, eventId, ct);
        if (!HasConsent(memberId, "MATCHING") && !HasConsent(memberId, "MATCH"))
            throw new DomainException("MATCHING_CONSENT_REQUIRED", 403);
        // A published event becomes ACTIVE once it has started; the database only allows Live Mode
        // sessions (and matching eligibility) for ACTIVE events with an active matching policy.
        // Saved before the session so the session insert sees the ACTIVE event.
        var activated = false;
        if (evt.Status == "PUBLISHED") { evt.Status = "ACTIVE"; evt.UpdatedAt = now; activated = true; }
        if (EventMatchingPolicies.EnsureDefault(store, evt.EventId, now) || activated) await store.SaveAsync(ct);
        var existing = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE");
        if (existing is not null && existing.ActiveUntil <= now)
        {
            DisableSession(existing);
            await store.SaveAsync(ct);
            existing = null;
        }
        // Extending also moves the session to the latest grant: the database rejects an active
        // session that points at an older LIVE_MODE consent (the app records one before each Go Live).
        if (existing is not null) { existing.ActiveUntil = Min(existing.StartedAt.AddHours(2), Min(now.AddMinutes(request.DurationMinutes), evt.EndsAt)); existing.ConsentRecordId = consent.Id; await store.SaveAsync(ct); return Map(existing); }
        var row = new LiveModeSession { EventId = eventId, MemberId = memberId, ConsentRecordId = consent.Id, StartedAt = now, ActiveUntil = Min(now.AddMinutes(request.DurationMinutes), evt.EndsAt) };
        store.Add(row);
        AddChange(memberId, "LIVE_MODE", eventId, "UPSERT", new { row.SessionId, event_id = eventId, row.Status, row.ActiveUntil });
        AddOutbox("LIVE_MODE", row.SessionId, "LiveModeChanged.v1", new { session_id = row.SessionId, event_id = eventId, member_id = memberId, row.Status, row.ActiveUntil });
        await store.SaveAsync(ct);
        return Map(row);
    }

    public Task<LiveModeResponse> ExtendLiveModeAsync(string memberId, string eventId, LiveModeExtendRequest request, string idempotencyKey, CancellationToken ct, string? version = null) =>
        store.RunEventWriteAsync("event-write:live:" + memberId, null,
            () => ExtendLockedAsync(memberId, eventId, request, idempotencyKey, ct, version), ct);

    private async Task<LiveModeResponse> ExtendLockedAsync(string memberId, string eventId, LiveModeExtendRequest request, string idempotencyKey, CancellationToken ct, string? version)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (request.DurationMinutes is < 5 or > 120) throw new DomainException("LIVE_MODE_DURATION_INVALID");
        await store.LockEventResourceAsync(eventId, ct);
        var evt = FindEventFor(memberId, eventId);
        EnsureNotDeletionPending(memberId);
        var now = DateTimeOffset.UtcNow;
        var session = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE");
        if (request.SessionId is not null && session?.SessionId != request.SessionId)
            throw new DomainException("LIVE_SESSION_CHANGED", 409);
        if (session is null || session.ActiveUntil <= now || evt.EndsAt <= now) throw new DomainException("LIVE_MODE_NOT_ACTIVE", 409);
        const string scope = "event.extend_live_mode";
        var requestHash = Hash(scope, memberId, eventId, request.DurationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var replay = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == scope && x.ActorId == memberId && x.IdempotencyKey == idempotencyKey);
        if (replay is not null)
        {
            if (replay.RequestHash != requestHash) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return session.SessionId == replay.ResponseRef ? Map(session) : throw new DomainException("LIVE_MODE_NOT_ACTIVE", 409);
        }
        if (version is not null && version != Map(session).ETag) throw new DomainException("ETAG_MISMATCH", 412);
        if (!evt.LiveModeEnabled) throw new DomainException("LIVE_MODE_DISABLED", 409);
        // Same rule as Go Live: the database rejects an active session on an older or withdrawn LIVE_MODE consent.
        var consent = LatestGrantedConsent(memberId, "LIVE_MODE") ?? throw new DomainException("LIVE_MODE_CONSENT_REQUIRED", 403);
        await RequireIntentAsync(memberId, eventId, ct);
        if (!HasConsent(memberId, "MATCHING") && !HasConsent(memberId, "MATCH"))
            throw new DomainException("MATCHING_CONSENT_REQUIRED", 403);
        // Only active_until moves: no new match request, so the member keeps the same matches.
        session.ActiveUntil = Min(session.StartedAt.AddHours(2), Min(session.ActiveUntil.AddMinutes(request.DurationMinutes), evt.EndsAt));
        session.ConsentRecordId = consent.Id;
        store.Add(new IdempotencyRecord { Scope = scope, IdempotencyKey = idempotencyKey, ActorId = memberId, RequestHash = requestHash, StatusCode = 200, ResponseRef = session.SessionId, ExpiresAt = now.AddHours(24) });
        AddChange(memberId, "LIVE_MODE", eventId, "UPSERT", new { session.SessionId, event_id = eventId, session.Status, session.ActiveUntil });
        AddOutbox("LIVE_MODE", session.SessionId, "LiveModeChanged.v1", new { session_id = session.SessionId, event_id = eventId, member_id = memberId, session.Status, session.ActiveUntil });
        await store.SaveAsync(ct);
        return Map(session);
    }

    public async Task StopLiveModeAsync(string memberId, string eventId, CancellationToken ct, string? expectedSessionId = null, string? version = null)
    {
        var session = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE") ?? throw new DomainException("LIVE_MODE_NOT_ACTIVE", 404);
        if (expectedSessionId is not null && session.SessionId != expectedSessionId)
            throw new DomainException("LIVE_SESSION_CHANGED", 409);
        if (version is not null && version != Map(session).ETag) throw new DomainException("ETAG_MISMATCH", 412);
        DisableSession(session);
        await store.SaveAsync(ct);
    }

    private void DisableSession(LiveModeSession session)
    {
        session.Status = "DISABLED";
        session.UpdatedAt = DateTimeOffset.UtcNow;
        session.RevokedAt = session.UpdatedAt;
        AddChange(session.MemberId, "LIVE_MODE", session.EventId, "DELETE", null);
        AddOutbox("LIVE_MODE", session.SessionId, "LiveModeChanged.v1", new { session_id = session.SessionId, event_id = session.EventId, member_id = session.MemberId, session.Status });
    }

    public async Task RecordPresenceAsync(string memberId, string eventId, PresenceRequest request, CancellationToken ct)
    {
        _ = FindEventFor(memberId, eventId);
        EnsureNotDeletionPending(memberId);
        if (string.IsNullOrWhiteSpace(request.CoarseCell) || request.CoarseCell.Length > 32 || request.Source is not ("CHECK_IN" or "FOREGROUND_GEO" or "VENUE_ZONE")) throw new DomainException("PRESENCE_INVALID");
        var session = store.LiveSessions.SingleOrDefault(x => x.EventId == eventId && x.MemberId == memberId && x.Status == "ACTIVE" && x.ActiveUntil > DateTimeOffset.UtcNow)
            ?? throw new DomainException("LIVE_MODE_NOT_ACTIVE", 403);
        var observed = request.ObservedAt == default ? DateTimeOffset.UtcNow : request.ObservedAt.ToUniversalTime();
        if (Math.Abs((DateTimeOffset.UtcNow - observed).TotalMinutes) > 10) throw new DomainException("PRESENCE_STALE");
        store.Add(new EventPresence { SessionId = session.SessionId, CoarseCell = request.CoarseCell, ObservedAt = observed, ExpiresAt = Min(session.ActiveUntil, observed.AddHours(2)), Source = request.Source });
        AddOutbox("LIVE_MODE", session.SessionId, "EventPresenceRefreshed.v1", new { session_id = session.SessionId, event_id = eventId, member_id = memberId, expires_at = Min(session.ActiveUntil, observed.AddHours(2)) });
        await store.SaveAsync(ct);
    }

    // Recipient only. Never disclose a decline or the sender's identity to a caller
    // polling another member's requests. Only an exact, active acceptance reveals a name.
    public IReadOnlyList<NearbyDecisionResponse> NearbyDecisions(string memberId, string[] requestIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (requestIds.Length is 0 or > 40 || requestIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 64))
            throw new DomainException("NEARBY_REQUEST_IDS_INVALID");
        EnsureNotDeletionPending(memberId);
        var now = DateTimeOffset.UtcNow;
        var inactive = InactiveRequestSenders;
        var blocked = store.Blocks.Where(b => b.RemovedAt == null &&
            (b.BlockerMemberId == memberId || b.BlockedMemberId == memberId))
            .Select(b => b.BlockerMemberId == memberId ? b.BlockedMemberId : b.BlockerMemberId);
        var rows = store.ConnectionRequests.Where(r => r.RecipientMemberId == memberId &&
                requestIds.Contains(r.RequestId) && r.ContextId == null &&
                (r.NearbyId != null || r.Note == "Met nearby on Ol-ga") &&
                !inactive.Contains(r.SenderMemberId) && !blocked.Contains(r.SenderMemberId))
            .Select(r => new
            {
                r.RequestId, r.NearbyId,
                Pending = r.Status == "PENDING" && r.ExpiresAt > now,
                Connected = r.Status == "ACCEPTED" && store.Connections.Any(c =>
                    c.AcceptedRequestId == r.RequestId && c.Status == "ACTIVE" &&
                    ((c.MemberLowId == memberId && c.MemberHighId == r.SenderMemberId) ||
                     (c.MemberHighId == memberId && c.MemberLowId == r.SenderMemberId))),
                Name = r.Status == "ACCEPTED" ? store.Profiles.Where(p => p.MemberId == r.SenderMemberId &&
                    p.Status == "ACTIVE").Select(p => p.DisplayName).FirstOrDefault() : null
            }).ToArray();
        var results = rows.ToDictionary(x => x.RequestId);
        return requestIds.Distinct().Select(id => results.TryGetValue(id, out var row)
            ? new NearbyDecisionResponse(id, row.NearbyId, row.Connected ? "CONNECTED" : row.Pending ? "PENDING" : "CLOSED",
                row.Connected ? row.Name : null)
            : new NearbyDecisionResponse(id, null, "UNAVAILABLE", null)).ToArray();
    }

    // A creation replay intentionally masks declines. Never use that receipt
    // as a Bluetooth grant. Check the exact pair and current state in one read.
    public Task<bool> CanDeliverNearbyAsync(string memberId, string requestId, string nearbyId, string peerId, string kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (kind is not ("commit" or "accept" or "name") || !Guid.TryParseExact(nearbyId, "D", out _) || memberId == peerId)
            return Task.FromResult(false);
        var sender = kind == "accept" ? peerId : memberId;
        var recipient = kind == "accept" ? memberId : peerId;
        var pair = Pair(sender, recipient);
        var now = DateTimeOffset.UtcNow;
        var accounts = store.Accounts.Where(a => a.Status == "ACTIVE" && a.DeletedAt == null);
        var profiles = store.Profiles.Where(p => p.Status == "ACTIVE");
        var allowed = store.ConnectionRequests.Any(r =>
            r.RequestId == requestId && r.SenderMemberId == sender && r.RecipientMemberId == recipient &&
            r.ContextId == null && (r.NearbyId == nearbyId ||
                (kind == "accept" && r.NearbyId == null && r.Note == "Met nearby on Ol-ga")) &&
            r.ExpiresAt > now &&
            accounts.Any(a => a.MemberId == sender && accounts.Any(b => b.MemberId == recipient && b.CommunityId == a.CommunityId)) &&
            profiles.Any(p => p.MemberId == sender) && profiles.Any(p => p.MemberId == recipient) &&
            !store.LivePreferences.Any(p => (p.MemberId == sender || p.MemberId == recipient) && p.Paused) &&
            !store.Blocks.Any(b => b.RemovedAt == null &&
                ((b.BlockerMemberId == sender && b.BlockedMemberId == recipient) ||
                 (b.BlockerMemberId == recipient && b.BlockedMemberId == sender))) &&
            (kind == "commit"
                ? r.Status == "PENDING" && !store.Connections.Any(c => c.MemberLowId == pair.Low && c.MemberHighId == pair.High)
                : r.Status == "ACCEPTED" && store.Connections.Any(c => c.AcceptedRequestId == r.RequestId &&
                    c.MemberLowId == pair.Low && c.MemberHighId == pair.High && c.Status == "ACTIVE")));
        return Task.FromResult(allowed);
    }

    public Task<ConnectionRequestResponse> CreateConnectionRequestAsync(string senderId, ConnectionRequestCreate request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        if (senderId == request.RecipientMemberId) throw new DomainException("SELF_CONNECTION_INVALID");
        // Serialize quota checks across recipients, then take the existing unordered pair lock.
        return store.RunEventWriteAsync($"connection-request:{PairKey(senderId, request.RecipientMemberId)}", "request-sender:" + senderId,
            () => CreateRequestLockedAsync(senderId, request, idempotencyKey, ct), ct);
    }

    private async Task<ConnectionRequestResponse> CreateRequestLockedAsync(string senderId, ConnectionRequestCreate request, string idempotencyKey, CancellationToken ct)
    {
        EnsureNotDeletionPending(senderId);
        if (request.NearbyId is not null && (!Guid.TryParseExact(request.NearbyId, "D", out _) || request.ContextId is not null))
            throw new DomainException("NEARBY_ID_INVALID");
        var nearby = request.NearbyId is not null || request.Note?.Trim() == "Met nearby on Ol-ga";
        if (nearby || request.ContextId is not null || request.MatchResultId is not null)
        {
            // Wait for either member's concurrent pause/stop to commit before evaluating eligibility.
            await store.LockEventResourceAsync("live:" + senderId, ct);
            await store.LockEventResourceAsync("live:" + request.RecipientMemberId, ct);
        }
        if (request.ContextId == SciInvitation) throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
        if (request.ContextId is not null) return await CreateCommitAsync(senderId, request, idempotencyKey, ct);
        // Legacy upgrades can retain a pre-existing request ID. Keep the client ID
        // replayable even after that request has been answered on another device.
        if (request.NearbyId is not null)
        {
            var prior = store.ConnectionRequests.SingleOrDefault(x => x.SenderMemberId == senderId && x.NearbyId == request.NearbyId);
            if (prior is not null)
            {
                if (prior.RecipientMemberId != request.RecipientMemberId || prior.Note != request.Note?.Trim() ||
                    prior.MatchResultId != request.MatchResultId || prior.CreationHash != null && prior.CreationHash != Hash(JsonSerializer.Serialize(request, JsonOptions)))
                    throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                return Map(prior) with { Status = "PENDING" };
            }
        }
        var requestId = $"req_{Hash("social.request", senderId, idempotencyKey)[..32]}";
        var fingerprint = Hash(JsonSerializer.Serialize(request, JsonOptions));
        var replay = store.ConnectionRequests.SingleOrDefault(x => x.RequestId == requestId);
        if (replay is not null)
        {
            if (replay.RecipientMemberId != request.RecipientMemberId || replay.Note != request.Note?.Trim() ||
                replay.MatchResultId != request.MatchResultId || (replay.CreationHash is not null && replay.CreationHash != fingerprint))
                throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return Map(replay) with { Status = "PENDING" };
        }
        if ((nearby || request.MatchResultId is not null) && store.LivePreferences.Any(x =>
            (x.MemberId == senderId || x.MemberId == request.RecipientMemberId) && x.Paused))
            throw new DomainException("VISIBILITY_PAUSED", 409);
        _ = FindProfile(senderId);
        _ = FindProfile(request.RecipientMemberId);
        if (IsBlocked(senderId, request.RecipientMemberId)) throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
        if (IsConnected(senderId, request.RecipientMemberId)) throw new DomainException("CONNECTION_EXISTS", 409);
        var now = DateTimeOffset.UtcNow;
        var existing = store.ConnectionRequests.SingleOrDefault(x => x.Status == "PENDING" &&
            x.SenderMemberId == senderId && x.RecipientMemberId == request.RecipientMemberId);
        if (existing is not null && existing.ExpiresAt > now)
        {
            if (request.NearbyId is not null && existing.NearbyId != request.NearbyId)
            {
                if (existing.ContextId is not null || existing.NearbyId is not null || existing.Note != "Met nearby on Ol-ga")
                    throw new DomainException("PENDING_REQUEST_EXISTS", 409);
                // Upgrade the legacy copy without publishing a second alert.
                if (existing.MatchResultId != request.MatchResultId || request.Note?.Trim() != existing.Note)
                    throw new DomainException("PENDING_REQUEST_EXISTS", 409);
                existing.CreationHash = fingerprint;
                existing.NearbyId = request.NearbyId;
                existing.UpdatedAt = now;
                AddChange(existing.RecipientMemberId, "CONNECTION_REQUEST", existing.RequestId, "UPSERT",
                    new { existing.RequestId, existing.SenderMemberId, existing.Status, existing.ExpiresAt, existing.NearbyId });
                await store.SaveAsync(ct);
            }
            return Map(existing);
        }
        if (store.ConnectionRequests.Any(x => x.Status == "PENDING" && x.ExpiresAt > now &&
            x.SenderMemberId == request.RecipientMemberId && x.RecipientMemberId == senderId))
            throw new DomainException("INCOMING_REQUEST_EXISTS", 409);
        if (request.Note?.Length > 500) throw new DomainException("CONNECTION_NOTE_INVALID");
        // Release the pending-pair index before the insert, inside the same transaction.
        if (existing is not null)
        {
            existing.Status = "EXPIRED";
            existing.UpdatedAt = now;
            await store.SaveAsync(ct);
        }
        var row = new ConnectionRequest { RequestId = requestId, CreationHash = fingerprint, NearbyId = request.NearbyId, SenderMemberId = senderId, RecipientMemberId = request.RecipientMemberId, ContextId = request.ContextId, MatchResultId = request.MatchResultId, Note = request.Note?.Trim(), ExpiresAt = DateTimeOffset.UtcNow.AddDays(Math.Clamp(request.ExpiresInDays, 1, 30)) };
        row.FromPhoneContact = request.FromPhoneContact && !nearby && request.MatchResultId is null;
        store.Add(row);
        AddChange(request.RecipientMemberId, "CONNECTION_REQUEST", row.RequestId, "UPSERT", new { row.RequestId, row.SenderMemberId, row.Status, row.ExpiresAt, request.NearbyId });
        AddOutbox("CONNECTION_REQUEST", row.RequestId, "ConnectionRequestCreated.v1", new { request_id = row.RequestId, sender_member_id = senderId, recipient_member_id = request.RecipientMemberId });
        await store.SaveAsync(ct);
        return Map(row);
    }

    private async Task<ConnectionRequestResponse> CreateCommitAsync(string senderId, ConnectionRequestCreate request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        // The ID comes from the sender's Idempotency-Key, so a retry finds and returns the same Commit.
        var requestId = $"cmt_{Hash("social.commit", senderId, idempotencyKey)[..32]}";
        var fingerprint = Hash(JsonSerializer.Serialize(request, JsonOptions));
        var replay = store.ConnectionRequests.SingleOrDefault(x => x.RequestId == requestId);
        if (replay is not null)
        {
            if (replay.RecipientMemberId != request.RecipientMemberId || replay.ContextId != request.ContextId ||
                replay.MatchResultId != request.MatchResultId ||
                (replay.CreationHash is not null ? replay.CreationHash != fingerprint :
                    replay.Note != CommitPlans.Encode(CommitPlans.Validate(request.Plan), request.Note)))
                throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return Map(replay, CommitPlans.LimitPerEvent - CommitsUsed(senderId, replay.ContextId!));
        }

        var plan = CommitPlans.Validate(request.Plan);
        await store.LockEventResourceAsync(request.ContextId!, ct);
        var evt = FindEventFor(senderId, request.ContextId!);
        // No meeting spots exist yet, so any SPOT is unknown.
        if (plan.WhereType == "SPOT") throw new DomainException("MEETING_SPOT_NOT_FOUND", 404);
        _ = FindProfile(senderId);
        // A blocked or hidden recipient looks like an unknown one, so a block is never revealed.
        if (!ActiveProfileRows.Any(x => x.MemberId == request.RecipientMemberId) || IsBlocked(senderId, request.RecipientMemberId))
            throw new DomainException("PROFILE_NOT_FOUND", 404);
        if (!IsAttending(evt.EventId, senderId)) throw new DomainException("EVENT_REGISTRATION_REQUIRED", 403);
        var now = DateTimeOffset.UtcNow;
        if (!store.LiveSessions.Any(x => x.EventId == evt.EventId && x.MemberId == senderId && x.Status == "ACTIVE" && x.ActiveUntil > now))
            throw new DomainException("COMMIT_SENDER_NOT_LIVE", 403);
        if (!IsAttending(evt.EventId, request.RecipientMemberId)) throw new DomainException("EVENT_REGISTRATION_REQUIRED", 403);

        if (!evt.LiveModeEnabled || evt.Status != "ACTIVE" || evt.StartsAt > now || evt.EndsAt <= now)
            throw new DomainException("EVENT_NOT_LIVE", 409);
        var recipient = request.RecipientMemberId;
        var prefs = store.LivePreferences.Where(x => x.MemberId == senderId || x.MemberId == recipient).ToArray();
        if (prefs.Any(x => x.Paused)) throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
        if (store.MatchingPolicies.Any(x => x.EventId == evt.EventId && x.Status == "ACTIVE" && x.CheckInRequired) &&
            (!store.Registrations.Any(x => x.EventId == evt.EventId && x.MemberId == senderId && x.Status == "CHECKED_IN") ||
             !store.Registrations.Any(x => x.EventId == evt.EventId && x.MemberId == recipient && x.Status == "CHECKED_IN")))
            throw new DomainException("EVENT_CHECK_IN_REQUIRED", 403);
        var policy = prefs.SingleOrDefault(x => x.MemberId == recipient)?.CommitFrom ?? "fits";
        if (policy != "fits" && !await store.CanReceiveCommitAsync(recipient, senderId, evt.EventId, policy, request.MatchResultId, ct))
            throw new DomainException("CONNECTION_NOT_ALLOWED", 403);

        var toRecipient = store.ConnectionRequests.Where(x => x.SenderMemberId == senderId && x.RecipientMemberId == request.RecipientMemberId).ToArray();
        // A declined Commit still counts as sent until it expires, so the sender can't tell.
        if (toRecipient.Any(x => x.ExpiresAt > now && (x.Status == "PENDING" || (x.Status == "DECLINED" && x.ContextId == evt.EventId))))
            throw new DomainException("COMMIT_ALREADY_SENT", 409);
        var used = CommitsUsed(senderId, evt.EventId);
        if (used >= CommitPlans.LimitPerEvent) throw new DomainException("COMMIT_LIMIT_REACHED", 409);
        var note = CommitPlans.Encode(plan, request.Note);
        if (note.Length > 500) throw new DomainException("CONNECTION_NOTE_INVALID");

        var stale = toRecipient.Where(x => x.Status == "PENDING" && x.ExpiresAt <= now).ToArray();
        foreach (var expired in stale) { expired.Status = "EXPIRED"; expired.UpdatedAt = now; }
        if (stale.Length > 0) await store.SaveAsync(ct);
        var row = new ConnectionRequest { RequestId = requestId, CreationHash = fingerprint, NearbyId = request.NearbyId, SenderMemberId = senderId, RecipientMemberId = request.RecipientMemberId, ContextId = evt.EventId, MatchResultId = request.MatchResultId, Note = note, ExpiresAt = evt.EndsAt };
        store.Add(row);
        AddChange(request.RecipientMemberId, "CONNECTION_REQUEST", row.RequestId, "UPSERT", new { request_id = row.RequestId, event_id = evt.EventId, row.Status, row.ExpiresAt });
        AddOutbox("CONNECTION_REQUEST", row.RequestId, "ConnectionRequestCreated.v1", new { request_id = row.RequestId, sender_member_id = senderId, recipient_member_id = request.RecipientMemberId, context_id = evt.EventId });
        await store.SaveAsync(ct);
        return Map(row, CommitPlans.LimitPerEvent - used - 1);
    }

    public Task<CommitQuotaResponse> GetCommitQuotaAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var evt = FindEventFor(memberId, eventId);
        var used = CommitsUsed(memberId, evt.EventId);
        return Task.FromResult(new CommitQuotaResponse(CommitPlans.LimitPerEvent, used, Math.Max(0, CommitPlans.LimitPerEvent - used)));
    }

    public Task<IReadOnlyList<MeetingSpotResponse>> GetMeetingSpotsAsync(string memberId, string eventId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = FindEventFor(memberId, eventId);
        // The database has no meeting-spot table yet; the app always offers "Their choice".
        return Task.FromResult<IReadOnlyList<MeetingSpotResponse>>([]);
    }

    public async Task<IReadOnlyList<IncomingCommitResponse>> GetIncomingCommitsAsync(string memberId, string? eventId, CancellationToken ct, string? cursor = null)
    {
        var now = DateTimeOffset.UtcNow;
        ct.ThrowIfCancellationRequested();
        var blocked = store.Blocks.Where(b => b.RemovedAt == null &&
            (b.BlockerMemberId == memberId || b.BlockedMemberId == memberId))
            .Select(b => b.BlockerMemberId == memberId ? b.BlockedMemberId : b.BlockerMemberId);
        var inactive = InactiveRequestSenders;
        // Exclude invisible senders before limiting the inbox so they cannot crowd out visible requests.
        var openEvents = store.Events.Where(e => (e.Status == "ACTIVE" || e.Status == "PUBLISHED") && e.EndsAt > now).Select(e => e.EventId);
        var query = store.ConnectionRequests
            .Where(x => x.RecipientMemberId == memberId && x.Status == "PENDING" && x.ExpiresAt > now && (eventId == null || x.ContextId == eventId))
            .Where(x => x.ContextId == null || x.ContextId == SciInvitation || openEvents.Contains(x.ContextId))
            .Where(x => !blocked.Contains(x.SenderMemberId) && !inactive.Contains(x.SenderMemberId));
        if (cursor is not null)
        {
            var after = IncomingCursor.Parse(cursor);
            query = query.Where(x => x.CreatedAt < after.CreatedAt ||
                (x.CreatedAt == after.CreatedAt && string.Compare(x.RequestId, after.RequestId) > 0));
        }
        var rows = query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.RequestId).Take(IncomingCursor.PageSize).ToArray();
        var events = CommitEvents(rows);
        var profiles = ActiveProfiles(rows.Select(x => x.SenderMemberId));
        var matchIds = rows.Where(x => x.MatchResultId != null).Select(x => x.MatchResultId!.Value).Distinct().ToArray();
        var scores = matchIds.Length == 0 ? new Dictionary<long, MatchScore>() : (await store.GetMatchScoresAsync(matchIds, ct)).ToDictionary(x => x.MatchResultId);

        return rows.Select(x =>
        {
            var profile = profiles.GetValueOrDefault(x.SenderMemberId);
            // A score counts only when it is this sender's match for this recipient.
            var score = x.MatchResultId is { } id && scores.TryGetValue(id, out var s) && s.RequesterId == x.SenderMemberId && s.CandidateId == memberId ? s.Score : (decimal?)null;
            var isCommit = IsEventCommit(x.ContextId);
            return new IncomingCommitResponse(x.RequestId, x.ContextId, isCommit ? events[x.ContextId!] : null, isCommit ? PlanOf(x) : null,
                new CommitSenderSummary(profile?.Headline, profile?.Sector, Score: score), x.ExpiresAt, x.CreatedAt, isCommit ? null : x.Note, isCommit ? null : x.NearbyId);
        }).ToArray();
    }

    public Task<IReadOnlyList<OutgoingCommitResponse>> GetOutgoingCommitsAsync(string memberId, string? eventId, CancellationToken ct, string? cursor = null)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        var query = store.ConnectionRequests
            .Where(x => x.SenderMemberId == memberId && (eventId == null || x.ContextId == eventId));
        if (cursor is not null)
        {
            var after = IncomingCursor.Parse(cursor);
            query = query.Where(x => x.CreatedAt < after.CreatedAt ||
                (x.CreatedAt == after.CreatedAt && string.Compare(x.RequestId, after.RequestId) > 0));
        }
        var rows = query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.RequestId).Take(IncomingCursor.PageSize).ToArray();
        var events = CommitEvents(rows);
        var profiles = ActiveProfiles(rows.Select(x => x.RecipientMemberId));
        var acceptedIds = rows.Where(x => x.Status == "ACCEPTED").Select(x => x.RequestId).ToArray();
        var conversations = (from request in store.ConnectionRequests
                             from connection in store.Connections
                             join conversation in store.Conversations on connection.ConnectionId equals conversation.ConnectionId
                             where acceptedIds.Contains(request.RequestId)
                               && (connection.AcceptedRequestId == request.RequestId || connection.ConnectionId == request.RepeatConnectionId)
                             select new { request.RequestId, conversation.ConversationId }).ToDictionary(x => x.RequestId, x => x.ConversationId);

        IReadOnlyList<OutgoingCommitResponse> result = rows.Select(x =>
        {
            var profile = profiles.GetValueOrDefault(x.RecipientMemberId);
            var accepted = x.Status == "ACCEPTED";
            // DECLINED is reported exactly like PENDING, then EXPIRED once the room closes.
            var status = accepted ? "ACCEPTED" : x.Status is "PENDING" or "DECLINED" && x.ExpiresAt > now ? "PENDING" : "EXPIRED";
            var isCommit = IsEventCommit(x.ContextId);
            return new OutgoingCommitResponse(x.RequestId, x.ContextId, isCommit ? events[x.ContextId!] : null, isCommit ? PlanOf(x) : null,
                new CommitRecipientSummary(profile?.Headline, profile?.Sector, accepted ? profile?.DisplayName : null),
                status, x.ExpiresAt, x.CreatedAt, accepted ? conversations.GetValueOrDefault(x.RequestId) : null, isCommit ? null : x.Note);
        }).ToArray();
        return Task.FromResult(result);
    }

    public async Task<ConnectionResponse?> DecideConnectionRequestAsync(string memberId, string requestId, ConnectionDecisionRequest request, string idempotencyKey, CancellationToken ct)
    {
        EnsureNotDeletionPending(memberId);
        var row = store.ConnectionRequests.SingleOrDefault(x => x.RequestId == requestId && x.RecipientMemberId == memberId) ?? throw new DomainException("CONNECTION_REQUEST_NOT_FOUND", 404);
        // Use the same eligibility on stale clients and acceptance replays as in the inbox.
        if (InactiveRequestSenders.Contains(row.SenderMemberId)) throw new DomainException("CONNECTION_REQUEST_NOT_FOUND", 404);
        var isCommit = IsEventCommit(row.ContextId);
        // A lost response can be retried after the request or event expires.
        // Read the committed result without repeating contact or notification writes.
        if (row.Status == "ACCEPTED" && request.Decision == "ACCEPT")
        {
            var prior = store.IdempotencyRecords.SingleOrDefault(x => x.Scope == AcceptScope &&
                x.ActorId == memberId && x.IdempotencyKey == idempotencyKey);
            if (prior is { StatusCode: 200 } && prior.ExpiresAt > DateTimeOffset.UtcNow)
            {
                if (prior.RequestHash != Hash(requestId, memberId, request.Decision))
                    throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
                if (IsBlocked(row.SenderMemberId, memberId)) throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
                var pair = Pair(row.SenderMemberId, memberId);
                var result = (from c in store.Connections
                              join chat in store.Conversations on c.ConnectionId equals chat.ConnectionId
                              where c.MemberLowId == pair.Low && c.MemberHighId == pair.High && c.Status == "ACTIVE" && chat.Status == "ACTIVE"
                                && (c.AcceptedRequestId == requestId || c.ConnectionId == row.RepeatConnectionId)
                              select new { c.ConnectionId, chat.ConversationId }).SingleOrDefault();
                if (result is null || prior.ResponseRef != $"{result.ConnectionId}:{result.ConversationId}")
                    throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
                return new ConnectionResponse(result.ConnectionId, row.SenderMemberId, "ACTIVE", result.ConversationId,
                    store.Profiles.Where(x => x.MemberId == row.SenderMemberId).Select(x => x.DisplayName).FirstOrDefault());
            }
        }
        if (isCommit && row.Status != "PENDING") throw new DomainException("COMMIT_NOT_PENDING", 409);
        if (isCommit && (row.ExpiresAt <= DateTimeOffset.UtcNow || !store.Events.Any(e => e.EventId == row.ContextId &&
            (e.Status == "ACTIVE" || e.Status == "PUBLISHED") && e.EndsAt > DateTimeOffset.UtcNow)))
            throw new DomainException("COMMIT_EXPIRED", 409);
        if (row.Status != "PENDING" || row.ExpiresAt <= DateTimeOffset.UtcNow) throw new DomainException("CONNECTION_REQUEST_NOT_PENDING", 409);
        if (request.Decision is not ("ACCEPT" or "DECLINE")) throw new DomainException("CONNECTION_DECISION_INVALID");
        if (request.Decision == "DECLINE")
        {
            row.Status = "DECLINED"; row.RespondedAt = DateTimeOffset.UtcNow; row.UpdatedAt = row.RespondedAt.Value;
            await store.SaveAsync(ct);
            // No body for any decline, so a general request's sender stays as anonymous as a Commit's.
            return null;
        }
        var accepted = await AcceptAsync(memberId, row, requestId, idempotencyKey, ct);
        // Names are revealed from the moment of Accept.
        return accepted with { DisplayName = store.Profiles.Where(x => x.MemberId == row.SenderMemberId).Select(x => x.DisplayName).FirstOrDefault() };
    }

    private async Task<ConnectionResponse> AcceptAsync(string memberId, ConnectionRequest row, string requestId, string idempotencyKey, CancellationToken ct)
    {
        var request = new ConnectionDecisionRequest("ACCEPT");
        if (IsBlocked(row.SenderMemberId, row.RecipientMemberId)) throw new DomainException("CONNECTION_NOT_ALLOWED", 403);
        if (store.IsRelational)
        {
            var connectionId = Hash("connection", requestId, memberId, idempotencyKey)[..32];
            var conversationId = Hash("conversation", requestId, memberId, idempotencyKey)[..32];
            var senderRecordId = $"cr_{Hash("sci-contact", row.SenderMemberId, row.RecipientMemberId)[..32]}";
            var recipientRecordId = $"cr_{Hash("sci-contact", row.RecipientMemberId, row.SenderMemberId)[..32]}";
            var contacts = new[]
            {
                new ConnectedContactSeed(senderRecordId, $"link_{Hash("sci-link", row.SenderMemberId, row.RecipientMemberId)[..32]}", row.SenderMemberId, row.RecipientMemberId,
                    identityProtector.ProtectContactLabel(row.SenderMemberId, senderRecordId, "Member")),
                new ConnectedContactSeed(recipientRecordId, $"link_{Hash("sci-link", row.RecipientMemberId, row.SenderMemberId)[..32]}", row.RecipientMemberId, row.SenderMemberId,
                    identityProtector.ProtectContactLabel(row.RecipientMemberId, recipientRecordId, "Member"))
            };
            var saved = await store.AcceptConnectionRequestAsync(requestId, memberId, connectionId, conversationId, idempotencyKey,
                Hash(requestId, memberId, request.Decision), contacts, ct);
            return new(saved.ConnectionId, row.SenderMemberId, "ACTIVE", saved.ConversationId);
        }
        if (store.IdempotencyRecords.Any(x => x.Scope == AcceptScope && x.ActorId == memberId && x.IdempotencyKey == idempotencyKey))
            throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
        void RememberAcceptance(string connectionId, string conversationId) => store.Add(new IdempotencyRecord
        {
            Scope = AcceptScope, ActorId = memberId, IdempotencyKey = idempotencyKey,
            RequestHash = Hash(requestId, memberId, request.Decision), StatusCode = 200,
            ResponseRef = $"{connectionId}:{conversationId}", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        var pair = Pair(row.SenderMemberId, row.RecipientMemberId);
        var existingConnection = store.Connections.SingleOrDefault(x => x.MemberLowId == pair.Low && x.MemberHighId == pair.High);
        if (existingConnection is not null)
        {
            if (existingConnection.Status != "ACTIVE" || !IsEventCommit(row.ContextId) || !store.Events.Any(x => x.EventId == row.ContextId))
                throw new DomainException("CONNECTION_EXISTS", 409);
            var existingConversation = store.Conversations.SingleOrDefault(x => x.ConnectionId == existingConnection.ConnectionId)
                ?? throw new DomainException("CONNECTION_NOT_ALLOWED", 409);
            row.Status = "ACCEPTED";
            row.RespondedAt = DateTimeOffset.UtcNow;
            row.UpdatedAt = row.RespondedAt.Value;
            row.RepeatConnectionId = existingConnection.ConnectionId;
            existingConversation.UpdatedAt = row.RespondedAt.Value;
            existingConversation.RowVersion++;
            foreach (var id in new[] { row.SenderMemberId, row.RecipientMemberId })
            {
                AddChange(id, "CONNECTION_REQUEST", row.RequestId, "UPSERT", new { request_id = row.RequestId, row.Status, conversation_id = existingConversation.ConversationId });
                AddChange(id, "CONVERSATION", existingConversation.ConversationId, "UPSERT", new { conversation_id = existingConversation.ConversationId, connection_id = existingConnection.ConnectionId });
            }
            AddOutbox("CONNECTION_REQUEST", row.RequestId, "CommitAccepted.v1", new { request_id = row.RequestId, sender_member_id = row.SenderMemberId,
                recipient_member_id = row.RecipientMemberId, connection_id = existingConnection.ConnectionId, conversation_id = existingConversation.ConversationId });
            RememberAcceptance(existingConnection.ConnectionId, existingConversation.ConversationId);
            await store.SaveAsync(ct);
            return new(existingConnection.ConnectionId, row.SenderMemberId, "ACTIVE", existingConversation.ConversationId);
        }
        row.Status = "ACCEPTED";
        row.RespondedAt = DateTimeOffset.UtcNow;
        var connection = new Connection { MemberLowId = pair.Low, MemberHighId = pair.High, AcceptedRequestId = row.RequestId };
        var conversation = new Conversation { ConnectionId = connection.ConnectionId };
        store.Add(connection); store.Add(conversation);
        store.Add(new ConversationParticipant { ConversationId = conversation.ConversationId, MemberId = row.SenderMemberId });
        store.Add(new ConversationParticipant { ConversationId = conversation.ConversationId, MemberId = row.RecipientMemberId });
        foreach (var id in new[] { row.SenderMemberId, row.RecipientMemberId }) AddChange(id, "CONNECTION", connection.ConnectionId, "UPSERT", new { connection.ConnectionId, member_id = id == row.SenderMemberId ? row.RecipientMemberId : row.SenderMemberId, conversation.ConversationId, connection.Status });
        AddOutbox("CONNECTION", connection.ConnectionId, "ConnectionAccepted.v1", new { connection_id = connection.ConnectionId, member_low_id = pair.Low, member_high_id = pair.High, conversation_id = conversation.ConversationId });
        RememberAcceptance(connection.ConnectionId, conversation.ConversationId);
        await store.SaveAsync(ct);
        return new(connection.ConnectionId, row.SenderMemberId, connection.Status, conversation.ConversationId);
    }

    public async Task BlockAsync(string memberId, BlockRequest request, CancellationToken ct)
    {
        if (memberId == request.MemberId) throw new DomainException("SELF_BLOCK_INVALID");
        if (!store.Blocks.Any(x => x.BlockerMemberId == memberId && x.BlockedMemberId == request.MemberId && x.RemovedAt == null)) store.Add(new MemberBlock { BlockerMemberId = memberId, BlockedMemberId = request.MemberId });
        foreach (var connection in store.Connections.Where(x => x.Status == "ACTIVE" && ((x.MemberLowId == memberId && x.MemberHighId == request.MemberId) || (x.MemberLowId == request.MemberId && x.MemberHighId == memberId))).ToArray()) { connection.Status = "DISCONNECTED"; connection.DisconnectedAt = DateTimeOffset.UtcNow; }
        foreach (var id in new[] { memberId, request.MemberId }) AddChange(id, "CONNECTION", PairKey(memberId, request.MemberId), "DELETE", null);
        AddOutbox("MEMBER_RELATIONSHIP", AggregateKey(Pair(memberId, request.MemberId).Low, Pair(memberId, request.MemberId).High), "MemberBlocked.v1", new { actor_member_id = memberId, target_member_id = request.MemberId });
        await store.SaveAsync(ct);
    }

    public Task<MemberReportResponse> ReportIncomingCommitAsync(string memberId, string requestId, CommitReportRequest request, CancellationToken ct)
    {
        var commit = RequireIncomingCommit(memberId, requestId);
        return ReportMemberAsync(memberId, commit.SenderMemberId, new(request.Category, request.Description, "REQUEST", requestId), ct);
    }

    public Task BlockIncomingCommitSenderAsync(string memberId, string requestId, CancellationToken ct)
    {
        var commit = RequireIncomingCommit(memberId, requestId);
        // Declined silently: the sender's outgoing list shows a decline exactly like a pending Commit.
        if (commit.Status == "PENDING") { commit.Status = "DECLINED"; commit.RespondedAt = DateTimeOffset.UtcNow; commit.UpdatedAt = commit.RespondedAt.Value; }
        return BlockAsync(memberId, new(commit.SenderMemberId), ct);
    }

    // Any status counts, so a declined, expired or accepted Commit can still be reported or blocked; so can a general request.
    private ConnectionRequest RequireIncomingCommit(string memberId, string requestId) =>
        store.ConnectionRequests.SingleOrDefault(x => x.RequestId == requestId && x.RecipientMemberId == memberId) ?? throw new DomainException("COMMIT_NOT_FOUND", 404);

    public Task<IReadOnlyList<BlockedMemberResponse>> GetBlocksAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var blocks = store.Blocks.Where(x => x.BlockerMemberId == memberId && x.RemovedAt == null).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToArray();
        var ids = blocks.Select(x => x.BlockedMemberId).ToArray();
        // Any profile row, not only active ones, so a hidden member can still be found and unblocked.
        var names = store.Profiles.Where(x => ids.Contains(x.MemberId)).ToDictionary(x => x.MemberId, x => x.DisplayName);
        IReadOnlyList<BlockedMemberResponse> result = blocks
            .Select(x => new BlockedMemberResponse(x.BlockedMemberId, string.IsNullOrWhiteSpace(names.GetValueOrDefault(x.BlockedMemberId)) ? null : names[x.BlockedMemberId], x.CreatedAt))
            .ToArray();
        return Task.FromResult(result);
    }

    public async Task UnblockAsync(string memberId, string blockedMemberId, CancellationToken ct)
    {
        var block = store.Blocks.FirstOrDefault(x => x.BlockerMemberId == memberId && x.BlockedMemberId == blockedMemberId && x.RemovedAt == null) ?? throw new DomainException("BLOCK_NOT_FOUND", 404);
        block.RemovedAt = DateTimeOffset.UtcNow;
        AddOutbox("MEMBER_RELATIONSHIP", AggregateKey(Pair(memberId, blockedMemberId).Low, Pair(memberId, blockedMemberId).High), "MemberUnblocked.v1", new { actor_member_id = memberId, target_member_id = blockedMemberId });
        await store.SaveAsync(ct);
    }

    public async Task<IReadOnlyList<ConnectionResponse>> GetConnectionsAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // A repeat meeting must not replace the original connection source.
        var result = (from c in store.Connections
                      where c.Status == "ACTIVE" && (c.MemberLowId == memberId || c.MemberHighId == memberId)
                      join chat in store.Conversations on c.ConnectionId equals chat.ConnectionId
                      join request in store.ConnectionRequests on c.AcceptedRequestId equals request.RequestId into requests
                      from r in requests.DefaultIfEmpty()
                      let other = c.MemberLowId == memberId ? c.MemberHighId : c.MemberLowId
                      let eventId = r != null && r.ContextId != SciInvitation ? r.ContextId : null
                      join original in store.Events on eventId equals original.EventId into originalEvents
                      from original in originalEvents.DefaultIfEmpty()
                      join venue in store.Venues on (original == null ? null : original.VenueId) equals venue.VenueId into venues
                      from venue in venues.DefaultIfEmpty()
                      select new ConnectionResponse(c.ConnectionId, other, c.Status, chat.ConversationId,
                          store.Profiles.Where(p => p.MemberId == other && p.Status == "ACTIVE").Select(p => p.DisplayName).FirstOrDefault(),
                          eventId != null ? "EVENT" : r != null && r.ContextId == SciInvitation ? "INVITATION" :
                          r != null && (r.NearbyId != null || r.MatchResultId != null || r.Note == "Met nearby on Ol-ga") ? "GO_LIVE" :
                          r != null && r.FromPhoneContact ? "PHONE_CONTACT" : "GENERAL",
                          eventId, original == null ? null : original.Name, c.ConnectedAt,
                          venue != null ? venue.Name : original == null ? null : original.CustomVenueText,
                          venue == null ? null : venue.City)).ToArray();
        if (store.IsRelational && result.Any(c => c.ConnectionSource is "GENERAL" or "INVITATION"))
        {
            var byPhone = await store.GetPhoneContactConnectionsAsync(memberId, ct);
            for (var i = 0; i < result.Length; i++)
                if (result[i].ConnectionSource is ("GENERAL" or "INVITATION") && byPhone.Contains(result[i].ConnectionId))
                    result[i] = result[i] with { ConnectionSource = "PHONE_CONTACT" };
        }
        return result;
    }

    public Task<ConversationListResponse> GetConversationsAsync(string memberId, string? cursor, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bounded = Math.Clamp(limit, 1, 50);
        var after = DecodeConversationCursor(cursor);
        var connections = store.Connections.Where(x => x.Status == "ACTIVE" && (x.MemberLowId == memberId || x.MemberHighId == memberId)).ToArray();
        var blocked = BlockedAmong(memberId, connections.Select(x => OtherMember(x, memberId)).ToArray());
        // A member's active connections are bounded, so the page is cut after building every summary.
        var ordered = BuildConversations(memberId, connections.Where(x => !blocked.Contains(OtherMember(x, memberId))).ToArray())
            .OrderByDescending(x => x.LastActivityAt).ThenByDescending(x => x.ConversationId, StringComparer.Ordinal);
        var remaining = after is null ? ordered : ordered.Where(x => x.LastActivityAt < after.Value.At || (x.LastActivityAt == after.Value.At && string.CompareOrdinal(x.ConversationId, after.Value.Id) < 0));
        var rows = remaining.Take(bounded + 1).ToArray();
        var page = rows.Take(bounded).ToArray();
        var hasMore = rows.Length > bounded;
        return Task.FromResult(new ConversationListResponse(page, hasMore ? EncodeConversationCursor(page[^1]) : null, hasMore));
    }

    public Task<ConversationResponse> GetConversationAsync(string memberId, string conversationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var connection = RequireConversationMember(memberId, conversationId);
        return Task.FromResult(BuildConversations(memberId, [connection]).Single(x => x.ConversationId == conversationId));
    }

    public async Task<ConversationResponse> MarkConversationReadAsync(string memberId, string conversationId, ConversationReadRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.LastReadMessageId) || request.LastReadMessageId.Length > 64) throw new DomainException("CONVERSATION_READ_INVALID");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        var connection = RequireConversationMember(memberId, conversationId);
        var upTo = store.Messages.SingleOrDefault(x => x.MessageId == request.LastReadMessageId && x.ConversationId == conversationId) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        // Only messages still unread are touched, so a retry after success does nothing.
        var unread = store.Messages
            .Where(x => x.ConversationId == conversationId && x.SenderMemberId != memberId && x.DeletedAt == null && x.ServerSequence <= upTo.ServerSequence
                && !store.MessageReceipts.Any(r => r.MessageId == x.MessageId && r.MemberId == memberId && r.ReadAt != null))
            .OrderBy(x => x.ServerSequence)
            .ToArray();
        var readAt = DateTimeOffset.UtcNow;
        if (store.IsRelational)
        {
            // chat.save_message_receipt writes the receipt, the read cursor, the outbox event and sync changes.
            // Per-message keys and hashes leave out readAt so a retry of the same request replays cleanly.
            foreach (var message in unread)
                await store.SaveMessageReceiptAsync(memberId, message.MessageId, new(ReadAt: readAt), $"read:{Hash(idempotencyKey, message.MessageId)[..59]}", Hash("chat.conversation_read", memberId, message.MessageId, idempotencyKey), ct);
            // Written after the receipts, so a crash in between loses only this event; clients recover through REST.
            if (unread.Length > 0)
            {
                AddConversationRead(memberId, connection, conversationId, unread[^1], readAt);
                await store.SaveAsync(ct);
            }
        }
        else if (unread.Length > 0)
        {
            foreach (var message in unread)
            {
                var row = store.MessageReceipts.SingleOrDefault(x => x.MessageId == message.MessageId && x.MemberId == memberId);
                if (row is null) { row = new MessageReceipt { MessageId = message.MessageId, MemberId = memberId }; store.Add(row); }
                row.DeliveredAt ??= readAt; row.ReadAt = readAt; row.UpdatedAt = readAt;
            }
            var participant = store.ConversationParticipants.SingleOrDefault(x => x.ConversationId == conversationId && x.MemberId == memberId);
            var current = participant?.LastReadMessageId is null ? 0 : store.Messages.Where(x => x.MessageId == participant.LastReadMessageId).Select(x => x.ServerSequence).SingleOrDefault();
            if (participant is not null && unread[^1].ServerSequence > current) participant.LastReadMessageId = unread[^1].MessageId;
            AddConversationRead(memberId, connection, conversationId, unread[^1], readAt);
            await store.SaveAsync(ct);
        }
        return BuildConversations(memberId, [connection]).Single(x => x.ConversationId == conversationId);
    }

    public async Task<ConversationResponse> MuteConversationAsync(string memberId, string conversationId, ConversationMuteRequest request, CancellationToken ct)
    {
        if (request.MutedUntil is { } until && until <= DateTimeOffset.UtcNow) throw new DomainException("CONVERSATION_MUTE_INVALID");
        var connection = RequireConversationMember(memberId, conversationId);
        var participant = store.ConversationParticipants.SingleOrDefault(x => x.ConversationId == conversationId && x.MemberId == memberId) ?? throw new DomainException("CONVERSATION_FORBIDDEN", 403);
        participant.MutedUntil = request.MutedUntil?.ToUniversalTime();
        AddChange(memberId, "CONVERSATION", conversationId, "UPSERT", new { conversation_id = conversationId, muted_until = participant.MutedUntil });
        await store.SaveAsync(ct);
        return BuildConversations(memberId, [connection]).Single(x => x.ConversationId == conversationId);
    }

    public async Task<MessageResponse> SendMessageAsync(string memberId, string conversationId, MessageCreateRequest request, string idempotencyKey, CancellationToken ct)
    {
        var isFile = request.MessageType == "FILE";
        if (string.IsNullOrWhiteSpace(request.MessageId) || request.MessageType is not ("TEXT" or "FILE" or "SYSTEM") || request.Body?.Length > 4000 || (request.MessageType == "TEXT" && string.IsNullOrWhiteSpace(request.Body))
            || isFile != !string.IsNullOrWhiteSpace(request.FileAssetId) || request.FileAssetId?.Length > 64) throw new DomainException("MESSAGE_INVALID");
        EnsureNotDeletionPending(memberId);
        if (store.IsRelational)
        {
            // The file asset joins the hash only when present, so TEXT hashes are unchanged.
            string?[] hashed = [memberId, conversationId, request.MessageId, request.MessageType, request.Body, request.ClientSentAt?.ToString("O"), .. isFile ? new[] { request.FileAssetId } : []];
            var saved = await store.SaveMessageAsync(memberId, conversationId, request, idempotencyKey, Hash(hashed), ct);
            return Map(saved, AttachmentsFor([saved]));
        }
        var conversation = store.Conversations.SingleOrDefault(x => x.ConversationId == conversationId) ?? throw new DomainException("CONVERSATION_NOT_FOUND", 404);
        var connection = store.Connections.Single(x => x.ConnectionId == conversation.ConnectionId);
        if (connection.Status != "ACTIVE" || (connection.MemberLowId != memberId && connection.MemberHighId != memberId)) throw new DomainException("CONVERSATION_FORBIDDEN", 403);
        var other = connection.MemberLowId == memberId ? connection.MemberHighId : connection.MemberLowId;
        if (IsBlocked(memberId, other)) throw new DomainException("CONVERSATION_FORBIDDEN", 403);
        var existing = store.Messages.SingleOrDefault(x => x.MessageId == request.MessageId);
        if (existing is not null) return Map(existing, AttachmentsFor([existing]));
        FileAsset? asset = null;
        if (isFile)
        {
            asset = store.FileAssets.SingleOrDefault(x => x.FileAssetId == request.FileAssetId);
            var linked = store.FileAssetLinks.Where(x => x.FileAssetId == request.FileAssetId && x.ResourceType == "MESSAGE" && x.RemovedAt == null).Select(x => x.ResourceId).FirstOrDefault();
            ChatFiles.EnsureAttachable(asset, linked, memberId, conversationId, request.MessageId, DateTimeOffset.UtcNow);
        }
        var sequence = store.Messages.Where(x => x.ConversationId == conversationId).Select(x => x.ServerSequence).DefaultIfEmpty().Max() + 1;
        var row = new Message { MessageId = request.MessageId, ConversationId = conversationId, SenderMemberId = memberId, MessageType = request.MessageType, Body = request.Body, ClientSentAt = request.ClientSentAt, ServerSequence = sequence };
        store.Add(row);
        if (asset is not null)
        {
            store.Add(new FileAssetLink { FileAssetId = asset.FileAssetId, ResourceType = "MESSAGE", ResourceId = row.MessageId, LinkedBy = memberId });
            asset.ExpiresAt = null; asset.UpdatedAt = DateTimeOffset.UtcNow;
        }
        foreach (var id in new[] { memberId, other }) AddChange(id, "MESSAGE", row.MessageId, "UPSERT", new { row.MessageId, row.ConversationId, row.SenderMemberId, row.Body, row.ServerSequence, row.CreatedAt });
        AddOutbox("MESSAGE", row.MessageId, "MessageCreated.v1", new { message_id = row.MessageId, conversation_id = conversationId, sender_member_id = memberId, recipient_member_id = other, row.ServerSequence });
        await store.SaveAsync(ct);
        return Map(row, AttachmentsFor([row]));
    }

    public async Task<ChatAttachmentUploadResponse> UploadChatAttachmentAsync(string memberId, string conversationId, Stream content, long contentLength, string? declaredContentType, string? fileName, string idempotencyKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128) throw new DomainException("IDEMPOTENCY_KEY_REQUIRED");
        var options = chatFileOptions ?? new ChatFileOptions();
        if (contentLength <= 0) throw new DomainException("ATTACHMENT_REQUIRED");
        if (contentLength > options.MaxBytes) throw new DomainException("ATTACHMENT_TOO_LARGE", 413);
        EnsureNotDeletionPending(memberId);
        RequireCanSend(memberId, conversationId);
        var fileAssetId = $"fil_{Hash("chat.attachment", memberId, idempotencyKey)[..32]}";
        var blobPath = ChatFiles.BlobPath(conversationId, fileAssetId);
        var existing = store.FileAssets.SingleOrDefault(x => x.FileAssetId == fileAssetId);
        if (existing is not null && (existing.BlobPath != blobPath || existing.SizeBytes != contentLength))
            throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);

        // Read at most one byte past the limit, so a wrong Content-Length can't push a larger file through.
        using var buffer = new MemoryStream((int)contentLength);
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > options.MaxBytes) throw new DomainException("ATTACHMENT_TOO_LARGE", 413);
        }
        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        var sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.Span)).ToLowerInvariant();
        if (existing is not null)
        {
            if (existing.Sha256 != sha256) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
            return new(existing.FileAssetId, existing.MediaType, existing.SizeBytes, existing.FileName);
        }

        var detected = ChatFiles.Detect(bytes.Span, declaredContentType) ?? throw new DomainException("ATTACHMENT_TYPE_INVALID", 415);
        if (bytes.Length > ChatFiles.MaxBytes(options, detected.Kind)) throw new DomainException("ATTACHMENT_TOO_LARGE", 413);
        if (detected.DurationMs > options.AudioMaxSeconds * 1000L) throw new DomainException("ATTACHMENT_TOO_LONG", 413);

        var safeName = ChatFiles.SafeFileName(fileName, detected);
        await (chatFileStorage ?? throw new InvalidOperationException("Chat file storage is not configured."))
            .UploadAsync(blobPath, new MemoryStream(buffer.GetBuffer(), 0, (int)buffer.Length, writable: false), detected.MediaType, sha256, ct);
        var now = DateTimeOffset.UtcNow;
        store.Add(new FileAsset
        {
            FileAssetId = fileAssetId,
            CommunityId = MemberCommunity(memberId) ?? "",
            OwnerMemberId = memberId,
            PurposeCode = ChatFiles.Purpose,
            ContainerName = ChatFiles.ContainerName,
            BlobPath = blobPath,
            BlobPathHash = Hash(ChatFiles.ContainerName, blobPath),
            FileName = safeName,
            MediaType = detected.MediaType,
            SizeBytes = bytes.Length,
            Sha256 = sha256,
            ExpiresAt = now.AddHours(options.UnsentFileExpiryHours),
            CreatedAt = now,
            UpdatedAt = now
        });
        // For the scanner that will move scan_status from PENDING; downloads wait for CLEAN.
        AddOutbox("FILE_ASSET", fileAssetId, "ChatFileUploaded.v1", new { file_asset_id = fileAssetId, conversation_id = conversationId, owner_member_id = memberId, container_name = ChatFiles.ContainerName, media_type = detected.MediaType, size_bytes = bytes.Length });
        await store.SaveAsync(ct);
        return new(fileAssetId, detected.MediaType, bytes.Length, safeName);
    }

    public async Task<ChatFileContent> GetMessageAttachmentAsync(string memberId, string messageId, CancellationToken ct)
    {
        var message = store.Messages.SingleOrDefault(x => x.MessageId == messageId && x.DeletedAt == null) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        RequireCanSend(memberId, message.ConversationId);
        var asset = (from link in store.FileAssetLinks
                     join file in store.FileAssets on link.FileAssetId equals file.FileAssetId
                     where link.ResourceType == "MESSAGE" && link.ResourceId == messageId && link.RemovedAt == null
                     select file).FirstOrDefault();
        if (asset is null || asset.LifecycleStatus is "DELETED" or "EXPIRED" or "QUARANTINED") throw new DomainException("ATTACHMENT_NOT_FOUND", 404);
        if (asset.ScanStatus != "CLEAN") throw new DomainException("ATTACHMENT_NOT_AVAILABLE", 409);
        var stream = await (chatFileStorage ?? throw new InvalidOperationException("Chat file storage is not configured."))
            .OpenReadAsync(asset.BlobPath, ct);
        return new(stream, asset.MediaType, asset.FileName, $"\"{asset.FileAssetId}\"");
    }

    public async Task StartTypingAsync(string memberId, string conversationId, CancellationToken ct)
    {
        var connection = RequireCanSend(memberId, conversationId);
        if (typingPublisher is not null) await typingPublisher.PublishAsync(memberId, OtherMember(connection, memberId), conversationId, ct);
    }

    public async Task<MessageReceiptResponse> SaveMessageReceiptAsync(string memberId, string messageId, MessageReceiptRequest request, string idempotencyKey, CancellationToken ct)
    {
        if (request.DeliveredAt is null && request.ReadAt is null) throw new DomainException("MESSAGE_RECEIPT_INVALID");
        if (store.IsRelational)
        {
            var saved = await store.SaveMessageReceiptAsync(memberId, messageId, request, idempotencyKey, Hash(memberId, messageId, request.DeliveredAt?.ToString("O"), request.ReadAt?.ToString("O")), ct);
            return new(saved.MessageId, saved.MemberId, saved.DeliveredAt, saved.ReadAt, saved.UpdatedAt);
        }
        var message = store.Messages.SingleOrDefault(x => x.MessageId == messageId && x.DeletedAt == null) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        _ = RequireConversationMember(memberId, message.ConversationId);
        if (message.SenderMemberId == memberId) throw new DomainException("MESSAGE_RECEIPT_FORBIDDEN", 403);
        var deliveredAt = request.DeliveredAt ?? request.ReadAt;
        if (request.ReadAt < deliveredAt) throw new DomainException("MESSAGE_RECEIPT_INVALID");
        var row = store.MessageReceipts.SingleOrDefault(x => x.MessageId == messageId && x.MemberId == memberId);
        if (row is null) { row = new MessageReceipt { MessageId = messageId, MemberId = memberId }; store.Add(row); }
        row.DeliveredAt ??= deliveredAt;
        row.ReadAt ??= request.ReadAt;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        var participant = store.ConversationParticipants.SingleOrDefault(x => x.ConversationId == message.ConversationId && x.MemberId == memberId);
        if (request.ReadAt is not null && participant is not null) participant.LastReadMessageId = messageId;
        await store.SaveAsync(ct);
        return new(row.MessageId, row.MemberId, row.DeliveredAt, row.ReadAt, row.UpdatedAt);
    }

    public async Task DeleteMessageAsync(string memberId, string messageId, CancellationToken ct)
    {
        var message = store.Messages.SingleOrDefault(x => x.MessageId == messageId) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        var connection = RequireConversationMember(memberId, message.ConversationId);
        if (message.SenderMemberId != memberId) throw new DomainException("MESSAGE_DELETE_FORBIDDEN", 403);
        if (message.DeletedAt is not null) return;
        // Soft delete: the body stays in the database for moderation but is never returned again.
        var now = DateTimeOffset.UtcNow;
        message.DeletedAt = now; message.UpdatedAt = now;
        var other = OtherMember(connection, memberId);
        foreach (var id in new[] { memberId, other }) AddChange(id, "MESSAGE", messageId, "DELETE", null);
        AddOutbox("MESSAGE", messageId, "MessageDeleted.v1", new { message_id = messageId, conversation_id = message.ConversationId, sender_member_id = memberId, recipient_member_id = other, server_sequence = message.ServerSequence, deleted_at = now });
        await store.SaveAsync(ct);
    }

    public async Task<MessageReportResponse> ReportMessageAsync(string memberId, string messageId, MessageReportRequest request, CancellationToken ct)
    {
        var category = request.Category?.Trim().ToUpperInvariant();
        if (category is not ("SPAM" or "HARASSMENT" or "INAPPROPRIATE" or "SCAM" or "OTHER") || request.Description?.Length > 2000) throw new DomainException("MESSAGE_REPORT_INVALID");
        var message = store.Messages.SingleOrDefault(x => x.MessageId == messageId) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        // Either participant may still report after a block or disconnect, so only membership is checked.
        var conversation = store.Conversations.SingleOrDefault(x => x.ConversationId == message.ConversationId) ?? throw new DomainException("MESSAGE_NOT_FOUND", 404);
        if (!store.Connections.Any(x => x.ConnectionId == conversation.ConnectionId && (x.MemberLowId == memberId || x.MemberHighId == memberId))) throw new DomainException("CONVERSATION_FORBIDDEN", 403);
        if (message.SenderMemberId == memberId) throw new DomainException("MESSAGE_REPORT_FORBIDDEN", 403);
        var existing = store.MemberReports.FirstOrDefault(x => x.ReporterMemberId == memberId && x.ResourceType == "MESSAGE" && x.ResourceId == messageId);
        if (existing is not null) return new(existing.ReportId, messageId, existing.Category, existing.Status, existing.CreatedAt);
        var report = new MemberReport { ReporterMemberId = memberId, ReportedMemberId = message.SenderMemberId, ResourceType = "MESSAGE", ResourceId = messageId, Category = category, Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim() };
        store.Add(report);
        // The admin reports list reads moderation cases, so each member report opens one.
        store.Add(new ModerationCase { CommunityId = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404), SourceType = "MEMBER_REPORT", SourceId = report.ReportId, SubjectMemberId = message.SenderMemberId, ResourceType = "MESSAGE", ResourceId = messageId });
        await store.SaveAsync(ct);
        return new(report.ReportId, messageId, report.Category, report.Status, report.CreatedAt);
    }

    public async Task<MemberReportResponse> ReportMemberAsync(string memberId, string reportedMemberId, MemberReportRequest request, CancellationToken ct)
    {
        if (memberId == reportedMemberId) throw new DomainException("SELF_REPORT_INVALID");
        var category = request.Category?.Trim().ToUpperInvariant();
        var resourceType = string.IsNullOrWhiteSpace(request.ResourceType) ? null : request.ResourceType.Trim().ToUpperInvariant();
        var resourceId = string.IsNullOrWhiteSpace(request.ResourceId) ? null : request.ResourceId.Trim();
        if (category is not ("SPAM" or "HARASSMENT" or "INAPPROPRIATE" or "FAKE_PROFILE" or "OTHER") || request.Description?.Length > 2000
            || resourceType is not (null or "PROFILE" or "REQUEST" or "MESSAGE") || resourceId?.Length > 64 || (resourceId is not null && resourceType is null))
            throw new DomainException("MEMBER_REPORT_INVALID");
        // Any profile row counts, so a member who blocked or hid from the reporter can still be reported without revealing it.
        var communityId = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
        if (!store.Profiles.Any(x => x.MemberId == reportedMemberId)
            || MemberCommunity(reportedMemberId) != communityId) throw new DomainException("PROFILE_NOT_FOUND", 404);
        // A named resource must belong to the reported member and involve the reporter.
        var resourceValid = (resourceType, resourceId) switch
        {
            (_, null) => true,
            ("PROFILE", _) => resourceId == reportedMemberId,
            ("REQUEST", _) => store.ConnectionRequests.Any(x => x.RequestId == resourceId && ((x.SenderMemberId == reportedMemberId && x.RecipientMemberId == memberId) || (x.SenderMemberId == memberId && x.RecipientMemberId == reportedMemberId))),
            _ => store.Messages.Any(x => x.MessageId == resourceId && x.SenderMemberId == reportedMemberId
                && store.Conversations.Any(c => c.ConversationId == x.ConversationId && store.Connections.Any(n => n.ConnectionId == c.ConnectionId && (n.MemberLowId == memberId || n.MemberHighId == memberId))))
        };
        if (!resourceValid) throw new DomainException("MEMBER_REPORT_INVALID");
        // One open report per reporter and member: open until admin actions or closes its case.
        var open = store.MemberReports.Any(x => x.ReporterMemberId == memberId && x.ReportedMemberId == reportedMemberId && x.Status == "OPEN"
            && store.ModerationCases.Any(c => c.SourceType == "MEMBER_REPORT" && c.SourceId == x.ReportId && (c.Status == "OPEN" || c.Status == "TRIAGED")));
        if (open) throw new DomainException("REPORT_ALREADY_OPEN", 409);
        var report = new MemberReport { ReporterMemberId = memberId, ReportedMemberId = reportedMemberId, ResourceType = resourceType ?? "PROFILE", ResourceId = resourceId ?? reportedMemberId, Category = category, Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim() };
        store.Add(report);
        store.Add(new ModerationCase { CommunityId = communityId, SourceType = "MEMBER_REPORT", SourceId = report.ReportId, SubjectMemberId = reportedMemberId, ResourceType = report.ResourceType, ResourceId = report.ResourceId });
        await store.SaveAsync(ct);
        return new(report.ReportId, report.Category, report.Status, report.CreatedAt);
    }

    public Task<IReadOnlyList<MessageResponse>> GetMessagesAsync(string memberId, string conversationId, long after, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = RequireConversationMember(memberId, conversationId);
        var page = store.Messages.Where(x => x.ConversationId == conversationId && x.ServerSequence > after).OrderBy(x => x.ServerSequence).Take(Math.Clamp(limit, 1, 100)).ToArray();
        var attachments = AttachmentsFor(page);
        IReadOnlyList<MessageResponse> result = page.Select(x => Map(x, attachments)).ToArray();
        return Task.FromResult(result);
    }

    public Task<MessageHistoryResponse> GetMessageHistoryAsync(string memberId, string conversationId, string? cursor, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = RequireConversationMember(memberId, conversationId);
        var messages = store.Messages.Where(x => x.ConversationId == conversationId);
        if (cursor is not null)
        {
            var before = DecodeMessageHistoryCursor(conversationId, cursor);
            messages = messages.Where(x => x.ServerSequence < before);
        }

        limit = Math.Clamp(limit, 1, 100);
        var rows = messages.OrderByDescending(x => x.ServerSequence).Take(limit + 1).ToArray();
        var page = rows.Take(limit).ToArray();
        var attachments = AttachmentsFor(page);
        var hasMore = rows.Length > limit;
        var nextCursor = hasMore
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes($"{conversationId}\n{page[^1].ServerSequence.ToString(CultureInfo.InvariantCulture)}"))
            : null;
        return Task.FromResult(new MessageHistoryResponse(page.Select(x => Map(x, attachments)).ToArray(), nextCursor, hasMore));
    }

    private static long DecodeMessageHistoryCursor(string conversationId, string cursor)
    {
        if (cursor.Length <= 128)
        {
            try
            {
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('\n');
                if (parts.Length == 2 && parts[0] == conversationId &&
                    long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var before) && before > 0)
                    return before;
            }
            catch (FormatException)
            {
                throw new DomainException("MESSAGE_HISTORY_CURSOR_INVALID");
            }
        }
        throw new DomainException("MESSAGE_HISTORY_CURSOR_INVALID");
    }

    // The member's saved choices; a purpose with no row is on (push and email).
    public Task<IReadOnlyList<NotificationPreferenceResponse>> GetNotificationPreferencesAsync(string memberId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NotificationPreferenceResponse>>(store.NotificationPreferences
            .Where(x => x.MemberId == memberId)
            .OrderBy(x => x.PurposeCode)
            .AsEnumerable()
            .Select(x => new NotificationPreferenceResponse(x.PurposeCode, x.PushEnabled, x.EmailEnabled, x.QuietStartLocal, x.QuietEndLocal, x.TimezoneId, $"\"{x.RowVersion}\"", x.UpdatedAt))
            .ToList());

    public async Task<NotificationPreferenceResponse> SetNotificationPreferenceAsync(string memberId, NotificationPreferenceRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PurposeCode) || ((request.QuietStartLocal is null) != (request.QuietEndLocal is null)) || (request.QuietStartLocal is not null && string.IsNullOrWhiteSpace(request.TimezoneId))) throw new DomainException("NOTIFICATION_PREFERENCE_INVALID");
        var row = store.NotificationPreferences.SingleOrDefault(x => x.MemberId == memberId && x.PurposeCode == request.PurposeCode);
        if (row is null) { row = new NotificationPreference { MemberId = memberId, PurposeCode = request.PurposeCode }; store.Add(row); }
        row.PushEnabled = request.PushEnabled; row.EmailEnabled = request.EmailEnabled; row.QuietStartLocal = request.QuietStartLocal; row.QuietEndLocal = request.QuietEndLocal; row.TimezoneId = request.TimezoneId; row.UpdatedAt = DateTimeOffset.UtcNow;
        AddChange(memberId, "NOTIFICATION", request.PurposeCode, "UPSERT", new { request.PurposeCode, request.PushEnabled, request.EmailEnabled, request.QuietStartLocal, request.QuietEndLocal, request.TimezoneId, row.UpdatedAt });
        await store.SaveAsync(ct);
        return new(row.PurposeCode, row.PushEnabled, row.EmailEnabled, row.QuietStartLocal, row.QuietEndLocal, row.TimezoneId, $"\"{row.RowVersion}\"", row.UpdatedAt);
    }

    public async Task<DeviceResponse> RegisterDeviceAsync(string memberId, string deviceId, DeviceRegistrationRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 64 || request.Platform is not ("IOS" or "ANDROID")
            || string.IsNullOrWhiteSpace(request.AppVersion) || request.AppVersion.Length > 32
            || (request.PushProvider is null) != string.IsNullOrWhiteSpace(request.PushToken)
            || request.PushProvider is not (null or "APNS" or "FCM") || request.PushToken?.Length > 4096)
            throw new DomainException("DEVICE_REGISTRATION_INVALID");
        EnsureNotDeletionPending(memberId);
        var now = DateTimeOffset.UtcNow;
        var device = store.Devices.SingleOrDefault(x => x.DeviceId == deviceId);
        if (device is null) { device = new MemberDevice { DeviceId = deviceId, CreatedAt = now }; store.Add(device); }
        // The same installation signing in as another member moves to that member; tokens follow the device.
        device.MemberId = memberId; device.Platform = request.Platform; device.AppVersion = request.AppVersion.Trim();
        device.Status = "ACTIVE"; device.RevokedAt = null; device.LastSeenAt = now; device.UpdatedAt = now;

        if (request.PushProvider is not null)
        {
            var token = identityProtector.ProtectPushToken(deviceId, request.PushProvider, request.PushToken!.Trim());
            // A token is unique across devices: if the app was reinstalled the old installation's row moves here.
            var row = store.PushTokens.SingleOrDefault(x => x.TokenFingerprint == token.SubjectHash);
            if (row is null) { row = new PushToken { TokenFingerprint = token.SubjectHash, CreatedAt = now }; store.Add(row); }
            row.DeviceId = deviceId; row.Provider = request.PushProvider; row.TokenCiphertext = token.SubjectCiphertext;
            row.Status = "ACTIVE"; row.InvalidatedAt = null; row.UpdatedAt = now;
            // The provider rotated the token: the device's older ones stop being used.
            foreach (var old in store.PushTokens.Where(x => x.DeviceId == deviceId && x.Status == "ACTIVE" && x.TokenFingerprint != token.SubjectHash))
            { old.Status = "INVALID"; old.InvalidatedAt = now; old.UpdatedAt = now; }
        }
        await store.SaveAsync(ct);
        return MapDevice(device);
    }

    public async Task RevokeDeviceAsync(string memberId, string deviceId, CancellationToken ct)
    {
        var device = store.Devices.SingleOrDefault(x => x.DeviceId == deviceId && x.MemberId == memberId) ?? throw new DomainException("DEVICE_NOT_FOUND", 404);
        if (device.Status == "REVOKED") return;
        var now = DateTimeOffset.UtcNow;
        device.Status = "REVOKED"; device.RevokedAt = now; device.UpdatedAt = now;
        foreach (var token in store.PushTokens.Where(x => x.DeviceId == deviceId && x.Status == "ACTIVE"))
        { token.Status = "INVALID"; token.InvalidatedAt = now; token.UpdatedAt = now; }
        await store.SaveAsync(ct);
    }

    private DeviceResponse MapDevice(MemberDevice x) =>
        new(x.DeviceId, x.Platform, x.AppVersion, x.Status, x.Status == "ACTIVE" && store.PushTokens.Any(t => t.DeviceId == x.DeviceId && t.Status == "ACTIVE"), x.LastSeenAt);

    public async Task<PrivacyRequestResponse> CreatePrivacyRequestAsync(string memberId, PrivacyRequestCreate request, CancellationToken ct, VerifiedLogin? socialProof = null)
    {
        if (request.RequestType is not ("ACCESS" or "CORRECT" or "DELETE" or "EXPORT" or "CONSENT_SUPPORT")) throw new DomainException("PRIVACY_REQUEST_INVALID");
        var isDelete = request.RequestType == "DELETE";
        if (isDelete)
        {
            if (!request.Confirmed) throw new DomainException("PRIVACY_DELETION_CONFIRMATION_REQUIRED");
            var proof = request.Proof;
            if (proof is null || string.IsNullOrWhiteSpace(proof.Value) || string.IsNullOrWhiteSpace(proof.VerificationToken))
                throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403);
            if (proof.Provider != "APPLE" && store.Identities.Any(x => x.MemberId == memberId && x.Provider == "APPLE" && x.Status == "ACTIVE"))
                throw new DomainException("APPLE_VERIFICATION_REQUIRED", 403);
            // The API validates fresh email tokens; phone proofs are checked here, as with contact updates.
            var fingerprint = proof.Provider switch
            {
                "APPLE" or "GOOGLE" when socialProof is not null && socialProof.Provider == proof.Provider =>
                    identityProtector.ProtectSubject(memberId, proof.Provider, socialProof.Subject).SubjectHash,
                "EMAIL" => identityProtector.EmailLookupHash(proof.Value),
                "PHONE" when PhoneVerification().ValidateProof(proof.Value, proof.VerificationToken) => identityProtector.PhoneLookupHash(proof.Value),
                _ => throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403)
            };
            if (!store.Identities.Any(x => x.MemberId == memberId && x.Provider == proof.Provider &&
                x.ProviderSubjectHash == fingerprint && x.Status == "ACTIVE"))
                throw new DomainException("CONTACT_ACCOUNT_MISMATCH", 403);
        }
        if (isDelete && store.PrivacyRequests.Where(x => x.MemberId == memberId && x.RequestType == "DELETE" && OpenPrivacyStatuses.Contains(x.Status))
            .OrderBy(x => x.CreatedAt).FirstOrDefault() is { } existing)
        {
            // A fresh ownership confirmation also starts an old pending request instead of creating a second one.
            if (existing.Status != "PROCESSING")
            {
                existing.Status = "PROCESSING"; existing.VerifiedAt ??= DateTimeOffset.UtcNow; existing.UpdatedAt = DateTimeOffset.UtcNow;
                StartDeletion(memberId);
                AddChange(memberId, "PRIVACY_REQUEST", existing.PrivacyRequestId, "UPSERT", new { existing.PrivacyRequestId, existing.RequestType, existing.Status });
                await store.SaveAsync(ct);
            }
            return Map(existing);
        }
        var row = new PrivacyRequest { MemberId = memberId, CommunityId = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404), RequestType = request.RequestType, DueAt = DateTimeOffset.UtcNow.AddDays(30) };
        if (isDelete) { row.Status = "PROCESSING"; row.VerifiedAt = DateTimeOffset.UtcNow; }
        store.Add(row);
        if (isDelete) StartDeletion(memberId);
        AddChange(memberId, "PRIVACY_REQUEST", row.PrivacyRequestId, "UPSERT", new { row.PrivacyRequestId, row.RequestType, row.Status, row.CreatedAt, row.DueAt });
        AddOutbox("PRIVACY_REQUEST", row.PrivacyRequestId, "PrivacyRequestCreated.v1", new { privacy_request_id = row.PrivacyRequestId, member_id = memberId, row.RequestType });
        await store.SaveAsync(ct);
        return Map(row);
    }

    public Task<IReadOnlyList<PrivacyRequestResponse>> GetPrivacyRequestsAsync(string memberId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<PrivacyRequestResponse> result = store.PrivacyRequests.Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreatedAt).Take(50).AsEnumerable().Select(Map).ToArray();
        return Task.FromResult(result);
    }

    // What GET /v1/me/export covers: IAM (consents, privacy requests), profile, event registrations, social (Commits, connections), chat and NLP intents.
    private static readonly string[] ExportDomains = ["IAM", "PROFILE", "EVENT", "SOCIAL", "CHAT", "NLP"];

    public async Task<DataExportResponse> ExportMyDataAsync(string memberId, CancellationToken ct)
    {
        EnsureNotDeletionPending(memberId);
        var now = DateTimeOffset.UtcNow;
        var profileRow = store.Profiles.SingleOrDefault(x => x.MemberId == memberId);
        var account = store.Accounts.SingleOrDefault(x => x.MemberId == memberId);
        if (profileRow is null && account is null) throw new DomainException("MEMBER_NOT_REGISTERED", 404);
        var profile = profileRow is null ? null : WithContactHints(Map(profileRow));
        var intents = await store.GetMemberIntentsAsync(memberId, ct);

        var registrations = store.Registrations.Where(x => x.MemberId == memberId).OrderByDescending(x => x.RegisteredAt).ToArray();
        var eventIds = registrations.Select(x => x.EventId).ToArray();
        var eventNames = store.Events.Where(x => eventIds.Contains(x.EventId)).ToDictionary(x => x.EventId, x => x.Name);

        // Another member is named only while connected; before that they stay anonymous, as in the app.
        var connections = store.Connections.Where(x => x.MemberLowId == memberId || x.MemberHighId == memberId).OrderByDescending(x => x.ConnectedAt).ToArray();
        var connectionIds = connections.Select(x => x.ConnectionId).ToArray();
        var conversationByConnection = store.Conversations.Where(x => connectionIds.Contains(x.ConnectionId)).ToDictionary(x => x.ConnectionId, x => x.ConversationId);
        var connectedIds = connections.Where(x => x.Status == "ACTIVE").Select(x => OtherMember(x, memberId)).ToHashSet();
        var names = store.Profiles.Where(x => connectedIds.Contains(x.MemberId)).ToDictionary(x => x.MemberId, x => x.DisplayName);
        string? NameOf(string id) => connectedIds.Contains(id) ? names.GetValueOrDefault(id) : null;

        var requests = store.ConnectionRequests.Where(x => x.SenderMemberId == memberId || x.RecipientMemberId == memberId).OrderByDescending(x => x.CreatedAt).ToArray();
        ExportRequest Request(ConnectionRequest x, bool sent)
        {
            var other = sent ? x.RecipientMemberId : x.SenderMemberId;
            var isCommit = IsEventCommit(x.ContextId);
            var status = sent && isCommit && x.Status != "ACCEPTED" ? (x.Status is "PENDING" or "DECLINED" && x.ExpiresAt > now ? "PENDING" : "EXPIRED") : x.Status;
            var known = connectedIds.Contains(other) || (sent && !isCommit);
            return new ExportRequest(x.RequestId, x.ContextId, status, isCommit ? PlanOf(x) : null, sent && !isCommit ? x.Note : null, known ? other : null, NameOf(other), x.CreatedAt, x.ExpiresAt);
        }

        var messages = store.Messages.Where(x => x.SenderMemberId == memberId).OrderBy(x => x.CreatedAt).AsEnumerable()
            .Select(x => new ExportMessage(x.MessageId, x.ConversationId, x.MessageType, x.DeletedAt is null ? x.Body : null, x.CreatedAt, x.DeletedAt)).ToArray();
        // Received text is limited to conversations the member can still read in the app.
        var conversationIds = store.Conversations.Where(c => store.Connections.Any(link =>
            link.ConnectionId == c.ConnectionId && link.Status == "ACTIVE" &&
            (link.MemberLowId == memberId || link.MemberHighId == memberId))).Select(c => c.ConversationId);
        var receivedMessages = store.Messages.Where(x => x.SenderMemberId != memberId && x.MessageType == "TEXT" && conversationIds.Contains(x.ConversationId))
            .OrderBy(x => x.CreatedAt).AsEnumerable()
            .Select(x => new ExportMessage(x.MessageId, x.ConversationId, x.MessageType, x.DeletedAt is null ? x.Body : null, x.CreatedAt, x.DeletedAt)).ToArray();
        IReadOnlyList<ExportContact> contacts = exportContactRepository is null ? [] : await exportContactRepository.GetExportContactsAsync(memberId, ct);
        var consents = (from consent in store.Consents
                        join policy in store.ConsentPolicies on consent.PolicyId equals policy.PolicyId
                        where consent.MemberId == memberId
                        orderby consent.CapturedAt descending
                        select new ExportConsent(policy.PurposeCode, policy.Version, consent.Decision, consent.CapturedAt, consent.WithdrawnAt)).ToArray();
        var questionnaireRows = store.QuestionnaireResponses.Where(x => x.MemberId == memberId).OrderByDescending(x => x.UpdatedAt).ToArray();
        var questionnaireIds = questionnaireRows.Select(x => x.SectorQuestionnaireId).Distinct().ToArray();
        var questionnaires = store.SectorQuestionnaires.Where(x => questionnaireIds.Contains(x.Id)).ToDictionary(x => x.Id);
        var responseIds = questionnaireRows.Select(x => x.Id).ToArray();
        var answerRows = store.QuestionAnswers.Where(x => responseIds.Contains(x.ResponseId)).OrderBy(x => x.Id).ToArray();
        var questionIds = answerRows.Select(x => x.QuestionId).Distinct().ToArray();
        var questions = store.ProfileQuestions.Where(x => questionIds.Contains(x.Id)).ToDictionary(x => x.Id);
        var questionnaireExport = questionnaireRows.Select(response => new ExportIndustryQuestionnaire(
            response.ResponseId,
            questionnaires.GetValueOrDefault(response.SectorQuestionnaireId)?.SectorCode ?? "UNKNOWN",
            response.DefinitionVersion,
            response.Status,
            response.CompletedAt,
            answerRows.Where(x => x.ResponseId == response.Id).Select(answer =>
            {
                using var value = JsonDocument.Parse(answer.AnswerJson);
                var question = questions[answer.QuestionId];
                return new ExportQuestionAnswer(question.QuestionId, question.QuestionCode, value.RootElement.Clone(), answer.UpdatedAt);
            }).ToArray())).ToArray();

        // The export itself is recorded as a completed EXPORT request, so it is part of this file too. The database
        // completes a request only once each domain task is completed with evidence, so the tasks are saved first.
        var communityId = MemberCommunity(memberId) ?? throw new DomainException("MEMBER_NOT_FOUND", 404);
        await store.RunEventWriteAsync("event-write:privacy:" + memberId, null, async () =>
        {
            EnsureNotDeletionPending(memberId);
            // Fulfil the oldest open export with no separately managed evidence. Do not
            // close deletion, access or manually processed cases through this endpoint.
            var record = store.PrivacyRequests.Where(x => x.MemberId == memberId && x.CommunityId == communityId &&
                    x.RequestType == "EXPORT" && OpenPrivacyStatuses.Contains(x.Status) &&
                    !store.PrivacyTasks.Any(task => task.PrivacyRequestId == x.PrivacyRequestId))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.PrivacyRequestId).FirstOrDefault();
            if (record is null)
            {
                record = new PrivacyRequest { MemberId = memberId, CommunityId = communityId, RequestType = "EXPORT", Status = "PROCESSING", DueAt = now };
                store.Add(record);
                AddOutbox("PRIVACY_REQUEST", record.PrivacyRequestId, "PrivacyRequestCreated.v1",
                    new { privacy_request_id = record.PrivacyRequestId, member_id = memberId, record.RequestType });
            }
            record.VerifiedAt ??= now;
            foreach (var domain in ExportDomains)
                store.Add(new PrivacyRequestTask { PrivacyRequestId = record.PrivacyRequestId, DomainCode = domain, ActionType = "EXPORT",
                    Status = "COMPLETED", AttemptCount = 1, EvidenceCode = "CORE_SELF_SERVICE_EXPORT", StartedAt = now, CompletedAt = now });
            await store.SaveAsync(ct);
            record.Status = "COMPLETED"; record.CompletedAt = now; record.UpdatedAt = now;
            AddChange(memberId, "PRIVACY_REQUEST", record.PrivacyRequestId, "UPSERT",
                new { record.PrivacyRequestId, record.RequestType, record.Status, record.CreatedAt, record.DueAt });
            await store.SaveAsync(ct);
            return true;
        }, ct);
        var privacy = store.PrivacyRequests.Where(x => x.MemberId == memberId).OrderByDescending(x => x.CreatedAt).AsEnumerable().Select(Map).ToArray();

        return new DataExportResponse(now, memberId, profile, intents,
            registrations.Select(x => new ExportRegistration(x.EventId, eventNames.GetValueOrDefault(x.EventId), x.Status, x.RegisteredAt, x.CheckedInAt)).ToArray(),
            requests.Where(x => x.SenderMemberId == memberId).Select(x => Request(x, true)).ToArray(),
            requests.Where(x => x.RecipientMemberId == memberId).Select(x => Request(x, false)).ToArray(),
            connections.Select(x => { var other = OtherMember(x, memberId); return new ExportConnection(x.ConnectionId, x.Status, connectedIds.Contains(other) ? other : null, NameOf(other), x.ConnectedAt, x.DisconnectedAt, conversationByConnection.GetValueOrDefault(x.ConnectionId)); }).ToArray(),
            messages, consents, privacy, questionnaireExport, contacts, receivedMessages);
    }

    // A deletion request starts the erasure workflow (iam.member.deleted_at). From then on the member is out of
    // matching (NLP excludes deleted_at), profiles, attendee lists and Commits, and can't go live, send Commits or
    // messages. The worker erases data during PROCESSING, then records completion evidence.
    // Rejection before processing restores the member.
    private void StartDeletion(string memberId)
    {
        var now = DateTimeOffset.UtcNow;
        var account = store.Accounts.SingleOrDefault(x => x.MemberId == memberId);
        if (account is not null) { account.DeletedAt ??= now; account.Status = "DELETED"; }
        foreach (var session in store.LiveSessions.Where(x => x.MemberId == memberId && x.Status == "ACTIVE").ToArray())
        {
            session.Status = "DISABLED"; session.RevokedAt = now;
            AddChange(memberId, "LIVE_MODE", session.EventId, "DELETE", null);
            AddOutbox("LIVE_MODE", session.SessionId, "LiveModeChanged.v1", new { session_id = session.SessionId, event_id = session.EventId, member_id = memberId, session.Status });
        }
    }

    public Task<SyncResponse> GetChangesAsync(string memberId, long after, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bounded = Math.Clamp(limit, 1, 200);
        var communityId = MemberCommunity(memberId);
        var query = store.SyncChanges.Where(x => x.SyncSequence > after && (x.MemberScopeId == memberId ||
            (x.MemberScopeId == null && (x.ResourceType != "EVENT" || x.CommunityId == communityId)))).OrderBy(x => x.SyncSequence);
        var rows = query.Take(bounded + 1).ToArray();
        var hasMore = rows.Length > bounded;
        var page = rows.Take(bounded).Select(x => new SyncItem(x.SyncSequence, x.ResourceType, x.ResourceId, x.ChangeType, x.ResourceVersion, x.PayloadJson is null ? null : JsonSerializer.Deserialize<object>(x.PayloadJson, JsonOptions), x.OccurredAt)).ToArray();
        return Task.FromResult(new SyncResponse(page, page.Length == 0 ? null : EncodeCursor(page[^1].Sequence), hasMore));
    }

    private static readonly string[] OpenPrivacyStatuses = ["OPEN", "VERIFIED", "PROCESSING"];
    // Active profiles of members who haven't asked to delete their account.
    private IQueryable<MemberProfile> ActiveProfileRows => store.Profiles.Where(p => p.Status == "ACTIVE" && !store.Accounts.Any(a => a.MemberId == p.MemberId && a.DeletedAt != null));
    private IQueryable<string> InactiveRequestSenders =>
        store.Accounts.Where(a => a.Status != "ACTIVE" || a.DeletedAt != null).Select(a => a.MemberId);

    private bool IsDeletionPending(string memberId) => store.Accounts.Any(x => x.MemberId == memberId && x.DeletedAt != null);
    private void EnsureNotDeletionPending(string memberId) { if (IsDeletionPending(memberId)) throw new DomainException("MEMBER_NOT_ACTIVE", 403); }
    // Sign-in and sign-up answer for a member waiting for deletion; due_at comes from their latest deletion request still in force.
    private DomainException DeletionPending(string memberId)
    {
        var dueAt = store.PrivacyRequests
            .Where(x => x.MemberId == memberId && x.RequestType == "DELETE" && x.Status != "REJECTED")
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x.DueAt)
            .FirstOrDefault();
        return new DomainException("MEMBER_DELETION_PENDING", 409) { Details = new DeletionPendingDetails(dueAt) };
    }
    private MemberProfile FindProfile(string id) => ActiveProfileRows.SingleOrDefault(x => x.MemberId == id) ?? throw new DomainException("PROFILE_NOT_FOUND", 404);
    // A member only sees events in their own community; others behave as unknown (the database
    // refuses Live Mode across communities). Unknown accounts (InMemory fixtures) aren't scoped.
    private string? MemberCommunity(string memberId) => store.Accounts.Where(x => x.MemberId == memberId).Select(x => x.CommunityId).FirstOrDefault();
    private EventRecord FindEventFor(string memberId, string eventId)
    {
        var evt = FindEvent(eventId);
        var community = MemberCommunity(memberId);
        return community is null || evt.CommunityId == community ? evt : throw new DomainException("EVENT_NOT_FOUND", 404);
    }
    private EventRecord FindEvent(string id) => store.Events.SingleOrDefault(x => x.EventId == id && (x.Status == "PUBLISHED" || x.Status == "ACTIVE")) ?? throw new DomainException("EVENT_NOT_FOUND", 404);
    private bool HasConsent(string memberId, string purpose) => LatestGrantedConsent(memberId, purpose) is not null;
    private MemberConsent? LatestGrantedConsent(string memberId, string purpose) => (from consent in store.Consents join policy in store.ConsentPolicies on consent.PolicyId equals policy.PolicyId where consent.MemberId == memberId && policy.PurposeCode == purpose && policy.EffectiveFrom <= DateTimeOffset.UtcNow && policy.RetiredAt == null orderby consent.CapturedAt descending, consent.Id descending select consent).FirstOrDefault() is { Decision: "GRANTED", WithdrawnAt: null } value ? value : null;
    private bool IsBlocked(string a, string b) => store.Blocks.Any(x => x.RemovedAt == null && ((x.BlockerMemberId == a && x.BlockedMemberId == b) || (x.BlockerMemberId == b && x.BlockedMemberId == a)));
    private bool IsConnected(string a, string b) { var p = Pair(a, b); return store.Connections.Any(x => x.MemberLowId == p.Low && x.MemberHighId == p.High && x.Status == "ACTIVE"); }
    private Connection RequireConversationMember(string memberId, string conversationId) { var c = store.Conversations.SingleOrDefault(x => x.ConversationId == conversationId) ?? throw new DomainException("CONVERSATION_NOT_FOUND", 404); var link = store.Connections.Single(x => x.ConnectionId == c.ConnectionId); return link.Status == "ACTIVE" && (link.MemberLowId == memberId || link.MemberHighId == memberId) ? link : throw new DomainException("CONVERSATION_FORBIDDEN", 403); }
    // A participant of an open conversation, with no block either way: the same rule as chat.vw_authorized_conversation.can_send.
    private Connection RequireCanSend(string memberId, string conversationId)
    {
        var connection = RequireConversationMember(memberId, conversationId);
        if (store.Conversations.Any(x => x.ConversationId == conversationId && x.Status != "ACTIVE") || IsBlocked(memberId, OtherMember(connection, memberId)))
            throw new DomainException("CONVERSATION_FORBIDDEN", 403);
        return connection;
    }
    // Every Commit sent in the event counts, whatever happened to it.
    private int CommitsUsed(string senderId, string eventId) => store.ConnectionRequests.Count(x => x.SenderMemberId == senderId && x.ContextId == eventId);
    private bool IsAttending(string eventId, string memberId) => store.Registrations.Any(x => x.EventId == eventId && x.MemberId == memberId && (x.Status == "REGISTERED" || x.Status == "CHECKED_IN"));
    private const string SciInvitation = "SCI_INVITATION";
    private const string AcceptScope = "social.accept_connection_request";
    private static bool IsEventCommit(string? contextId) => contextId is not null && contextId != SciInvitation;

    private Dictionary<string, CommitEventSummary> CommitEvents(ConnectionRequest[] rows)
    {
        var ids = rows.Where(x => IsEventCommit(x.ContextId)).Select(x => x.ContextId!).Distinct().ToArray();
        var names = store.Events.Where(x => ids.Contains(x.EventId)).ToDictionary(x => x.EventId, x => x.Name);
        return ids.ToDictionary(id => id, id => new CommitEventSummary(id, names.GetValueOrDefault(id, "")));
    }
    private Dictionary<string, MemberProfile> ActiveProfiles(IEnumerable<string> memberIds)
    {
        var ids = memberIds.Distinct().ToArray();
        return ActiveProfileRows.Where(x => ids.Contains(x.MemberId)).ToDictionary(x => x.MemberId);
    }
    // Commits sent before plans existed default to "their choice, now".
    private static CommitPlanResponse PlanOf(ConnectionRequest x) => CommitPlans.ToResponse(CommitPlans.Decode(x.Note) ?? new(CommitPlans.TheirChoice, null, "NOW"), x.ContextId);

    private static string OtherMember(Connection x, string memberId) => x.MemberLowId == memberId ? x.MemberHighId : x.MemberLowId;
    private HashSet<string> BlockedAmong(string memberId, string[] ids) => store.Blocks
        .Where(x => x.RemovedAt == null && ((x.BlockerMemberId == memberId && ids.Contains(x.BlockedMemberId)) || (x.BlockedMemberId == memberId && ids.Contains(x.BlockerMemberId))))
        .Select(x => x.BlockerMemberId == memberId ? x.BlockedMemberId : x.BlockerMemberId)
        .ToHashSet();

    private ConversationResponse[] BuildConversations(string memberId, Connection[] connections)
    {
        var byConnection = connections.ToDictionary(x => x.ConnectionId);
        var connectionIds = byConnection.Keys.ToArray();
        var conversations = store.Conversations.Where(x => connectionIds.Contains(x.ConnectionId)).ToArray();
        var conversationIds = conversations.Select(x => x.ConversationId).ToArray();
        var otherIds = connections.Select(x => OtherMember(x, memberId)).ToArray();
        var profiles = store.Profiles.Where(x => otherIds.Contains(x.MemberId) && x.Status == "ACTIVE" && x.Visibility != "HIDDEN").ToDictionary(x => x.MemberId);
        var blocked = BlockedAmong(memberId, otherIds);
        var lastSequences = store.Messages
            .Where(x => conversationIds.Contains(x.ConversationId) && x.DeletedAt == null)
            .GroupBy(x => x.ConversationId)
            .Select(g => new { ConversationId = g.Key, Sequence = g.Max(x => x.ServerSequence) })
            .ToDictionary(x => x.ConversationId, x => x.Sequence);
        var sequences = lastSequences.Values.ToArray();
        var lastMessages = store.Messages
            .Where(x => conversationIds.Contains(x.ConversationId) && sequences.Contains(x.ServerSequence))
            .AsEnumerable()
            .Where(x => lastSequences.GetValueOrDefault(x.ConversationId) == x.ServerSequence)
            .ToDictionary(x => x.ConversationId);
        // Unread means a non-deleted message from the other member with no read receipt from this member.
        var unread = store.Messages
            .Where(x => conversationIds.Contains(x.ConversationId) && x.SenderMemberId != memberId && x.DeletedAt == null
                && !store.MessageReceipts.Any(r => r.MessageId == x.MessageId && r.MemberId == memberId && r.ReadAt != null))
            .GroupBy(x => x.ConversationId)
            .Select(g => new { ConversationId = g.Key, Count = g.Count() })
            .ToDictionary(x => x.ConversationId, x => x.Count);
        // An expired mute is reported as not muted.
        var now = DateTimeOffset.UtcNow;
        var mutedUntil = store.ConversationParticipants
            .Where(x => conversationIds.Contains(x.ConversationId) && x.MemberId == memberId && x.MutedUntil > now)
            .ToDictionary(x => x.ConversationId, x => x.MutedUntil);
        var originalRequests = connections.ToDictionary(x => x.AcceptedRequestId, x => x.ConnectionId);
        var requestIds = originalRequests.Keys.ToArray();
        var plans = store.ConnectionRequests.Where(x => x.Status == "ACCEPTED" && x.ContextId != null && x.ContextId != SciInvitation
            && (requestIds.Contains(x.RequestId) || (x.RepeatConnectionId != null && connectionIds.Contains(x.RepeatConnectionId))))
            .AsEnumerable().GroupBy(x => x.RepeatConnectionId ?? originalRequests[x.RequestId])
            .ToDictionary(x => x.Key, x => PlanOf(x.OrderByDescending(r => r.RespondedAt ?? r.CreatedAt)
                .ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.RequestId, StringComparer.Ordinal).First()));
        // Receipts on my messages can only come from the other member. Read marks everything up to a message,
        // so the highest receipted sequence is a watermark for the whole conversation.
        var myReceipts = from m in store.Messages
                         join r in store.MessageReceipts on m.MessageId equals r.MessageId
                         where conversationIds.Contains(m.ConversationId) && m.SenderMemberId == memberId && r.MemberId != memberId
                         select new { m.ConversationId, m.ServerSequence, r.DeliveredAt, r.ReadAt };
        var deliveredThrough = myReceipts.Where(x => x.DeliveredAt != null).GroupBy(x => x.ConversationId)
            .Select(g => new { ConversationId = g.Key, Sequence = g.Max(x => x.ServerSequence) }).ToDictionary(x => x.ConversationId, x => (long?)x.Sequence);
        var readThrough = myReceipts.Where(x => x.ReadAt != null).GroupBy(x => x.ConversationId)
            .Select(g => new { ConversationId = g.Key, Sequence = g.Max(x => x.ServerSequence) }).ToDictionary(x => x.ConversationId, x => (long?)x.Sequence);

        var lastAttachments = AttachmentsFor(lastMessages.Values);
        return conversations.Select(c =>
        {
            var connection = byConnection[c.ConnectionId];
            var otherId = OtherMember(connection, memberId);
            var profile = profiles.GetValueOrDefault(otherId);
            var last = lastMessages.GetValueOrDefault(c.ConversationId);
            return new ConversationResponse(c.ConversationId, c.ConnectionId, c.Status, otherId, profile?.DisplayName, profile?.Headline, profile?.Sector,
                last is null ? null : Map(last, lastAttachments), unread.GetValueOrDefault(c.ConversationId), last?.CreatedAt ?? c.CreatedAt,
                c.Status == "ACTIVE" && connection.Status == "ACTIVE" && !blocked.Contains(otherId), mutedUntil.GetValueOrDefault(c.ConversationId), plans.GetValueOrDefault(connection.ConnectionId),
                deliveredThrough.GetValueOrDefault(c.ConversationId), readThrough.GetValueOrDefault(c.ConversationId));
        }).ToArray();
    }

    private static string EncodeConversationCursor(ConversationResponse x) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x.LastActivityAt.UtcTicks}:{x.ConversationId}")));
    private static (DateTimeOffset At, string Id)? DecodeConversationCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split(':', 2);
            if (parts.Length == 2 && long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
                && ticks <= DateTimeOffset.MaxValue.UtcTicks && parts[1].Length is > 0 and <= 64)
                return (new DateTimeOffset(ticks, TimeSpan.Zero), parts[1]);
        }
        catch (FormatException) { }
        throw new DomainException("CONVERSATION_CURSOR_INVALID");
    }

    private void AddChange(string? memberId, string type, string id, string change, object? payload) => store.Add(new SyncChange { MemberScopeId = memberId, ResourceType = type, ResourceId = id, ChangeType = change, PayloadJson = payload is null ? null : JsonSerializer.Serialize(payload, JsonOptions) });
    // Tells the sender's devices that the reader has read their messages up to last_read_server_sequence.
    private void AddConversationRead(string readerId, Connection connection, string conversationId, Message lastRead, DateTimeOffset readAt) =>
        AddOutbox("CONVERSATION", conversationId, "ConversationRead.v1", new { conversation_id = conversationId, reader_member_id = readerId, sender_member_id = OtherMember(connection, readerId), last_read_message_id = lastRead.MessageId, last_read_server_sequence = lastRead.ServerSequence, read_at = readAt });
    private void AddOutbox(string aggregateType, string aggregateId, string eventType, object payload) => store.Add(new OutboxEvent { AggregateType = aggregateType, AggregateId = aggregateId, EventType = eventType, PayloadJson = JsonSerializer.Serialize(payload, JsonOptions) });
    private static (string Low, string High) Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
    // ops.outbox_event.aggregate_id is varchar(64). Keep the readable "a:b" key when it fits;
    // otherwise use a deterministic hash so real 36-character event/member IDs still fit.
    private static string AggregateKey(string a, string b)
    {
        var key = $"{a}:{b}";
        return key.Length <= 64 ? key : $"agg_{Hash("outbox.aggregate", a, b)[..60]}";
    }

    private static string PairKey(string a, string b) { var p = Pair(a, b); return $"{p.Low}:{p.High}"; }
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
    private static string NormalizeSectorCode(string value)
    {
        var code = value?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64) throw new DomainException("INDUSTRY_INVALID");
        return code;
    }

    private static ProfileQuestionResponse MapQuestion(ProfileQuestion question, bool isRequired, int sortOrder)
    {
        using var configuration = JsonDocument.Parse(question.ConfigurationJson);
        return new(question.QuestionId, question.QuestionCode, question.QuestionVersion, question.Prompt,
            question.AnswerType, isRequired, sortOrder, configuration.RootElement.Clone());
    }

    private static void ValidateAnswer(ProfileQuestion question, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new DomainException("QUESTION_ANSWER_INVALID");
        using var configurationDocument = JsonDocument.Parse(question.ConfigurationJson);
        var configuration = configurationDocument.RootElement;
        static void RequireOnly(JsonElement answer, string property)
        {
            if (answer.EnumerateObject().Count() != 1 || !answer.TryGetProperty(property, out _))
                throw new DomainException("QUESTION_ANSWER_INVALID");
        }
        HashSet<string> Options()
        {
            if (!configuration.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array)
                throw new DomainException("QUESTION_CONFIGURATION_INVALID", 500);
            return options.EnumerateArray()
                .Select(x => x.GetProperty("code").GetString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .ToHashSet(StringComparer.Ordinal);
        }

        switch (question.AnswerType)
        {
            case "SINGLE_SELECT":
                RequireOnly(value, "option_code");
                var option = value.GetProperty("option_code");
                if (option.ValueKind != JsonValueKind.String || !Options().Contains(option.GetString()!))
                    throw new DomainException("QUESTION_ANSWER_INVALID");
                break;
            case "MULTI_SELECT":
                RequireOnly(value, "option_codes");
                var optionCodes = value.GetProperty("option_codes");
                if (optionCodes.ValueKind != JsonValueKind.Array) throw new DomainException("QUESTION_ANSWER_INVALID");
                var selected = optionCodes.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToArray();
                var allowed = Options();
                var minimum = configuration.TryGetProperty("min_selections", out var min) ? min.GetInt32() : 0;
                var maximum = configuration.TryGetProperty("max_selections", out var max) ? max.GetInt32() : int.MaxValue;
                if (selected.Any(string.IsNullOrWhiteSpace) || selected.Length < minimum || selected.Length > maximum
                    || selected.Distinct(StringComparer.Ordinal).Count() != selected.Length || selected.Any(x => !allowed.Contains(x!)))
                    throw new DomainException("QUESTION_ANSWER_INVALID");
                break;
            case "TEXT":
                RequireOnly(value, "text");
                var text = value.GetProperty("text");
                var maximumLength = configuration.TryGetProperty("max_length", out var length) ? length.GetInt32() : 1000;
                if (text.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(text.GetString()) || text.GetString()!.Length > maximumLength)
                    throw new DomainException("QUESTION_ANSWER_INVALID");
                break;
            case "NUMBER":
                RequireOnly(value, "number");
                if (value.GetProperty("number").ValueKind != JsonValueKind.Number) throw new DomainException("QUESTION_ANSWER_INVALID");
                break;
            case "BOOLEAN":
                RequireOnly(value, "value");
                if (value.GetProperty("value").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new DomainException("QUESTION_ANSWER_INVALID");
                break;
            default:
                throw new DomainException("QUESTION_CONFIGURATION_INVALID", 500);
        }
    }

    private static IReadOnlyDictionary<string, string[]> BuildMatchingFeatures(
        IReadOnlyDictionary<string, ProfileQuestion> questions,
        IReadOnlyList<QuestionAnswerRequest> answers)
    {
        var features = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var answer in answers)
        {
            var question = questions[answer.QuestionId];
            if (question.AnswerType == "SINGLE_SELECT")
                features[question.QuestionCode] = [answer.Value.GetProperty("option_code").GetString()!];
            else if (question.AnswerType == "MULTI_SELECT")
                features[question.QuestionCode] = answer.Value.GetProperty("option_codes").EnumerateArray().Select(x => x.GetString()!).ToArray();
        }
        return features;
    }

    private static decimal CalculateCompleteness(MemberProfile x)
    {
        if (x.ProfessionalDetailsJson is null)
            return new[] { x.DisplayName, x.Headline, x.Biography, x.Sector }.Count(v => !string.IsNullOrWhiteSpace(v)) * 25m;
        var details = JsonSerializer.Deserialize<ProfessionalDetails>(x.ProfessionalDetailsJson, JsonOptions);
        var offerings = ReadOfferings(x);
        var fields = new[] { x.DisplayName, details?.RoleTitle, details?.Organization, details?.Industry, details?.City, details?.CustomerSegments };
        return Math.Round((fields.Count(v => !string.IsNullOrWhiteSpace(v)) + (offerings.Count > 0 ? 1 : 0)) * 100m / 7m, 2);
    }

    private static IReadOnlyList<ProfileOffering> ReadOfferings(MemberProfile profile) =>
        profile.OfferingsJson is null ? [] : JsonSerializer.Deserialize<ProfileOffering[]>(profile.OfferingsJson, JsonOptions) ?? [];

    private static void ValidateProfessionalDetails(ProfessionalDetails details)
    {
        var values = new[] { details.RoleTitle, details.Organization, details.Industry, details.City, details.Stage, details.CustomerSegments, details.Country, details.MemberType, details.Function, details.Seniority, details.Expertise, details.BuyingRemit, details.BuyingAuthority, details.InvestmentSectors, details.InvestmentStages, details.InvestmentRange };
        if (values.Any(value => value?.Length > 250) || details.TargetMarkets?.Count > 20 ||
            details.TargetMarkets?.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 120) == true ||
            details.CurrentMarkets?.Count > 20 || details.CurrentMarkets?.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 120) == true)
            throw new DomainException("PROFESSIONAL_DETAILS_INVALID");
    }

    private static void ValidateOfferings(IReadOnlyList<ProfileOffering> offerings)
    {
        if (offerings.Count > 20 || offerings.Any(x => x is null || string.IsNullOrWhiteSpace(x.OfferingId) ||
            x.OfferingId.Length > 64 || !x.OfferingId.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
            string.IsNullOrWhiteSpace(x.Description) || string.Join(' ', x.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Length < 50 || x.Description.Length > 1000 ||
            x.Name?.Length > 150 || x.Industry?.Length > 128 || x.BuyerIndustries?.Length > 250 ||
            x.VentureId?.Length > 64 || x.Markets?.Count > 20 || x.Markets?.Any(m => string.IsNullOrWhiteSpace(m) || m.Length > 120) == true ||
            x.TargetMarkets?.Count > 20 || x.TargetMarkets?.Any(m => string.IsNullOrWhiteSpace(m) || m.Length > 120) == true) ||
            offerings.Select(x => x.OfferingId).Distinct(StringComparer.Ordinal).Count() != offerings.Count)
            throw new DomainException("PROFILE_OFFERINGS_INVALID");
    }
    private static string EncodeCursor(long value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    private static void EnsureReplayMatches(IdempotencyClaim claim, string requestHash)
    {
        if (!string.Equals(claim.RequestHash, requestHash, StringComparison.Ordinal)) throw new DomainException("IDEMPOTENCY_KEY_REUSED", 409);
    }
    private async Task ReservePhoneAttemptAsync(string phoneHash, PhoneAttemptLimit limit, CancellationToken ct)
    {
        // Only new actions consume quota. A timeout may still have delivered an SMS.
        var delay = await store.ReservePhoneAttemptAsync(phoneHash, limit, DateTimeOffset.UtcNow, ct);
        if (delay > TimeSpan.Zero)
            throw new DomainException("PHONE_VERIFICATION_RATE_LIMITED", 429)
            {
                Details = new PhoneRetryAfter((int)Math.Ceiling(delay.TotalSeconds))
            };
    }

    private static DomainException ReplayFailure(IdempotencyClaim claim) => claim.StatusCode is null
        ? new DomainException("PHONE_VERIFICATION_IN_PROGRESS", 409)
        : new DomainException(claim.ResponseRef ?? "PHONE_VERIFICATION_REJECTED", claim.StatusCode ?? 409);
    private IPhoneVerificationProvider PhoneVerification() => phoneVerificationProvider ?? throw new DomainException("PHONE_VERIFICATION_UNAVAILABLE", 503);
    private static string Hash(params string?[] values) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', values)))).ToLowerInvariant();
    private ProfileResponse Map(MemberProfile x)
    {
        var latest = store.ProfileImages
            .Where(i => i.MemberId == x.MemberId && (i.Id == x.ProfileImageId || i.Status == "PENDING" || i.Status == "PROCESSING"))
            .OrderByDescending(i => i.CreatedAt)
            .FirstOrDefault();
        var imageUrl = x.ProfileImageId is null ? null : $"/v1/members/{Uri.EscapeDataString(x.MemberId)}/profile-picture?size=thumbnail";
        var imageStatus = latest?.Status == "APPROVED" ? "READY" : latest?.Status;
        var sectorNames = store.Sectors.Where(s => s.Status == "ACTIVE").ToDictionary(s => s.SectorCode, s => s.Name);
        var industries = store.MemberSectors
            .Where(s => s.MemberId == x.MemberId)
            .OrderByDescending(s => s.IsPrimary)
            .ThenBy(s => s.SectorCode)
            .AsEnumerable()
            .Select(s => new MemberIndustryResponse(s.SectorCode, sectorNames.GetValueOrDefault(s.SectorCode, s.SectorCode), s.IsPrimary, s.CustomSectorName))
            .ToArray();
        var questionnaireStatus = store.QuestionnaireResponses
            .Where(r => r.MemberId == x.MemberId && r.Status != "SUPERSEDED")
            .OrderByDescending(r => r.UpdatedAt)
            .Select(r => r.Status)
            .FirstOrDefault();
        return new(x.MemberId, x.DisplayName, x.Headline, x.Biography, x.Sector, x.Status, x.Visibility, x.CompletenessScore, $"\"{x.Version}\"", x.UpdatedAt, imageUrl, imageStatus, Industries: industries, IndustryQuestionnaireStatus: questionnaireStatus,
            ProfessionalDetails: x.ProfessionalDetailsJson is null ? null : JsonSerializer.Deserialize<ProfessionalDetails>(x.ProfessionalDetailsJson, JsonOptions),
            Offerings: ReadOfferings(x), MatchingReady: ReadOfferings(x).Count > 0);
    }
    public static string OriginalImagePath(string memberId, string imageId) => $"members/{Uri.EscapeDataString(memberId)}/{Uri.EscapeDataString(imageId)}/original";
    public static string DerivativeImagePath(string memberId, string imageId, int pixels) => $"members/{Uri.EscapeDataString(memberId)}/{Uri.EscapeDataString(imageId)}/avatar-{pixels}.webp";
    private static EventResponse Map(EventRecord x, bool checkInRequired, string? venue, int attendeeCount, int liveCount, bool? isRegistered, string? registrationStatus, string? registrationETag, string? venuePackage) => new(
        x.EventId, x.Name, x.StartsAt, x.EndsAt, x.Status, x.LiveModeEnabled, checkInRequired, venue ?? x.CustomVenueText,
        attendeeCount, liveCount, isRegistered, registrationStatus, registrationETag, x.HostMemberId, x.Capacity, x.Theme,
        venuePackage, x.Capacity is { } capacity ? Math.Max(0, capacity - attendeeCount) : null,
        Description: x.Description, VenueId: x.VenueId);
    private static LiveModeResponse Map(LiveModeSession x) => new(x.SessionId, x.EventId, x.Status, x.ActiveUntil, $"\"{x.RowVersion}\"");
    private static ConnectionRequestResponse Map(ConnectionRequest x) => new(x.RequestId, x.SenderMemberId, x.RecipientMemberId, x.Status, x.ExpiresAt);
    // The sender sees a declined Commit as PENDING.
    private static ConnectionRequestResponse Map(ConnectionRequest x, int commitsRemaining) => new(x.RequestId, x.SenderMemberId, x.RecipientMemberId, x.Status == "DECLINED" ? "PENDING" : x.Status, x.ExpiresAt, Math.Max(0, commitsRemaining));
    private static MessageResponse Map(Message x) => new(x.MessageId, x.ConversationId, x.SenderMemberId, x.MessageType, x.DeletedAt is null ? x.Body : null, x.ServerSequence, x.ModerationStatus, x.CreatedAt, x.DeletedAt);
    private static MessageResponse Map(Message x, IReadOnlyDictionary<string, MessageAttachment> attachments) => Map(x) with { Attachment = x.DeletedAt is null ? attachments.GetValueOrDefault(x.MessageId) : null };
    // The attached file of each FILE message, by message ID.
    private Dictionary<string, MessageAttachment> AttachmentsFor(IEnumerable<Message> messages)
    {
        var ids = messages.Where(x => x.MessageType == "FILE" && x.DeletedAt == null).Select(x => x.MessageId).ToArray();
        if (ids.Length == 0) return [];
        return (from link in store.FileAssetLinks
                join file in store.FileAssets on link.FileAssetId equals file.FileAssetId
                where link.ResourceType == "MESSAGE" && ids.Contains(link.ResourceId) && link.RemovedAt == null
                select new { link.ResourceId, file.FileAssetId, file.MediaType, file.SizeBytes, file.FileName })
            .AsEnumerable()
            .GroupBy(x => x.ResourceId)
            .ToDictionary(g => g.Key, g => { var x = g.First(); return new MessageAttachment(x.FileAssetId, x.MediaType, x.SizeBytes, x.FileName); });
    }
    private static PrivacyRequestResponse Map(PrivacyRequest x) => new(x.PrivacyRequestId, x.RequestType, x.Status, x.CreatedAt, x.DueAt,
        x.RequestType == "DELETE" ? x.Status switch { "PROCESSING" or "VERIFIED" => "Deleting your data", "COMPLETED" => "Deleted", "REJECTED" => "Request declined", _ => "Deletion requested" } : null);
}
