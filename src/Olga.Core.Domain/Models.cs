namespace Olga.Core.Domain;

public sealed class Community
{
    public string CommunityId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public string DefaultLocale { get; set; } = "en-IN";
    public long RowVersion { get; set; } = 1;
}

public sealed class AdminPrincipal
{
    public long AdminPrincipalKey { get; set; }
    public string AdminPrincipalId { get; set; } = "";
    public string IdentityProvider { get; set; } = "ENTRA";
    public string ProviderTenantId { get; set; } = "";
    public string ProviderSubjectHash { get; set; } = "";
    public byte[]? ProviderSubjectCiphertext { get; set; }
    public string DisplayName { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public long RowVersion { get; set; } = 1;
}

public sealed class AdminCommunityAccess
{
    public long AdminCommunityAccessId { get; set; }
    public string AdminPrincipalId { get; set; } = "";
    public string CommunityId { get; set; } = "";
    public string RoleCode { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset GrantedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public long RowVersion { get; set; } = 1;
}

public sealed class AdminEventAccess
{
    public long AdminEventAccessId { get; set; }
    public string AdminPrincipalId { get; set; } = "";
    public string EventId { get; set; } = "";
    public string PermissionCode { get; set; } = "";
    public DateTimeOffset GrantedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public long RowVersion { get; set; } = 1;
}

public sealed class AuditEvent
{
    public long AuditEventId { get; set; }
    public string? CommunityId { get; set; }
    public string ActorType { get; set; } = "ADMIN";
    public string? ActorId { get; set; }
    public string Action { get; set; } = "";
    public string? ResourceType { get; set; }
    public string? ResourceId { get; set; }
    public string Outcome { get; set; } = "SUCCESS";
    public string CorrelationId { get; set; } = "";
    public string? MetadataJson { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

// iam.member: the account row the database checks for community and status.
public sealed class MemberAccount
{
    public string MemberId { get; set; } = "";
    public string CommunityId { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    // Set when the member asks to delete their account (the erasure workflow start); NLP matching excludes them from then on.
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class MemberProfile
{
    public string MemberId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Headline { get; set; }
    public string? Biography { get; set; }
    public string? ProfessionalDetailsJson { get; set; }
    public string? OfferingsJson { get; set; }
    public string? Sector { get; set; }
    public string Visibility { get; set; } = "MEMBERS";
    public string Status { get; set; } = "DRAFT";
    public decimal CompletenessScore { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public long? ProfileImageId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Sector
{
    public string SectorCode { get; set; } = "";
    public string? ParentSectorCode { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public int SortOrder { get; set; }
}

public sealed class MemberSector
{
    public string MemberId { get; set; } = "";
    public string SectorCode { get; set; } = "";
    public string? CustomSectorName { get; set; }
    public bool IsPrimary { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SectorQuestionnaire
{
    public long Id { get; set; }
    public string QuestionnaireId { get; set; } = "";
    public string SectorCode { get; set; } = "";
    public int DefinitionVersion { get; set; } = 1;
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class ProfileQuestion
{
    public long Id { get; set; }
    public string QuestionId { get; set; } = "";
    public string? SectorCode { get; set; }
    public string QuestionCode { get; set; } = "";
    public int QuestionVersion { get; set; } = 1;
    public string Prompt { get; set; } = "";
    public string AnswerType { get; set; } = "";
    public bool IsRequired { get; set; }
    public int SortOrder { get; set; }
    public string ConfigurationJson { get; set; } = "{}";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class SectorQuestionnaireQuestion
{
    public long Id { get; set; }
    public long SectorQuestionnaireId { get; set; }
    public int DefinitionVersion { get; set; }
    public long ProfileQuestionId { get; set; }
    public bool IsRequired { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class MemberQuestionnaireResponse
{
    public long Id { get; set; }
    public string ResponseId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public long SectorQuestionnaireId { get; set; }
    public int DefinitionVersion { get; set; }
    public string Status { get; set; } = "DRAFT";
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class MemberQuestionAnswer
{
    public long Id { get; set; }
    public string AnswerId { get; set; } = "";
    public long ResponseId { get; set; }
    public long QuestionId { get; set; }
    public MemberQuestionnaireResponse Response { get; set; } = null!;
    public string AnswerJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class MemberProfileImage
{
    public long Id { get; set; }
    public string ImageId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public string OriginalBlobPath { get; set; } = "";
    public string? DisplayBlobPath { get; set; }
    public string? ThumbnailBlobPath { get; set; }
    public string DeclaredContentType { get; set; } = "";
    public long ContentLength { get; set; }
    public string ContentSha256 { get; set; } = "";
    public string Status { get; set; } = "PENDING";
    public string? FailureCode { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class ConsentPolicy
{
    public string PolicyId { get; set; } = "";
    public string PurposeCode { get; set; } = "";
    public string Version { get; set; } = "";
    public string Locale { get; set; } = "en";
    public string ContentHash { get; set; } = "";
    public DateTimeOffset EffectiveFrom { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class MemberConsent
{
    public long Id { get; set; }
    public string MemberId { get; set; } = "";
    public string PolicyId { get; set; } = "";
    public string Decision { get; set; } = "GRANTED";
    public DateTimeOffset CapturedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? WithdrawnAt { get; set; }
    public string CaptureChannel { get; set; } = "MOBILE";
    public string? EvidenceJson { get; set; }
}

public sealed class EventRecord
{
    public string EventId { get; set; } = "";
    public string CommunityId { get; set; } = "olga";
    public string? VenueId { get; set; }
    public string? HostMemberId { get; set; }
    public string Origin { get; set; } = "ADMIN";
    public short? Capacity { get; set; }
    public short? MinAttendees { get; set; }
    public string? Theme { get; set; }
    public string? VenuePackageId { get; set; }
    public string? CustomVenueText { get; set; }
    public string? CancellationReason { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string Status { get; set; } = "PUBLISHED";
    public bool LiveModeEnabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

// Per-event matching rules (event.event_matching_policy). Other columns use their database defaults.
public sealed class EventMatchingPolicy
{
    public long Id { get; set; }
    public string EventId { get; set; } = "";
    public short PolicyVersion { get; set; } = 1;
    public string Status { get; set; } = "ACTIVE";
    // When true, eligibility requires CHECKED_IN instead of merely REGISTERED.
    public bool CheckInRequired { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Venue
{
    public string Availability { get; set; } = "COMMUNITY";
    public string VenueId { get; set; } = "";
    public string? VenueType { get; set; }
    public string[] Cuisines { get; set; } = [];
    public string? Description { get; set; }
    public string? VenueGroup { get; set; }
    public string? Locality { get; set; }
    public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? ContactPhone { get; set; }
    public string CommunityId { get; set; } = "olga";
    public string Name { get; set; } = "";
    public string? City { get; set; }
    public string? Region { get; set; }
    public string CountryCode { get; set; } = "";
    public string TimezoneId { get; set; } = "UTC";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class VenueImage
{
    public long VenueImagePk { get; set; }
    public string ImageId { get; set; } = "";
    public string VenueId { get; set; } = "";
    public string Status { get; set; } = "PENDING";
    public string ContentType { get; set; } = "";
    public string ContentSha256 { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public long RowVersion { get; set; } = 1;
}

public sealed class VenuePackage
{
    public long Id { get; set; }
    public string VenuePackageId { get; set; } = "";
    public string VenueId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int PriceMinor { get; set; }
    public string Currency { get; set; } = "MYR";
    public short MinGuests { get; set; }
    public short MaxGuests { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class MemberIdentity
{
    public long Id { get; set; }
    public string MemberId { get; set; } = "";
    public string Provider { get; set; } = "";
    public string ProviderSubjectHash { get; set; } = "";
    public string? ProviderEmailHash { get; set; }
    public byte[] ProviderSubjectCiphertext { get; set; } = [];
    public string? DisplayHint { get; set; }
    public bool IsPrimary { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset? VerifiedAt { get; set; }
    public long RowVersion { get; set; } = 1;
}

public sealed class EventRegistration
{
    public long Id { get; set; }
    public string EventId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public string? InvitedByMemberId { get; set; }
    public string Status { get; set; } = "REGISTERED";
    public DateTimeOffset RegisteredAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CheckedInAt { get; set; }
    public string Source { get; set; } = "APP";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class LivePreference
{
    public string MemberId { get; set; } = "";
    public bool Paused { get; set; }
    public bool PrivacyInitialized { get; set; }
    public string CommitFrom { get; set; } = "fits";
    public string? GeneralShareId { get; set; }
    public DateTimeOffset? GeneralUntil { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long RowVersion { get; set; } = 1;
}

public sealed class LiveModeSession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public string EventId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public long ConsentRecordId { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset ActiveUntil { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class EventPresence
{
    public long Id { get; set; }
    public string SessionId { get; set; } = "";
    public string CoarseCell { get; set; } = "";
    public DateTimeOffset ObservedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string Source { get; set; } = "FOREGROUND_GEO";
}

public sealed class ConnectionRequest
{
    public bool FromPhoneContact { get; set; }
    public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
    public string SenderMemberId { get; set; } = "";
    public string RecipientMemberId { get; set; } = "";
    public string? ContextId { get; set; }
    public string? CreationHash { get; set; }
    public string? NearbyId { get; set; }
    public string? RepeatConnectionId { get; set; }
    public long? MatchResultId { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class Connection
{
    public string ConnectionId { get; set; } = Guid.NewGuid().ToString("N");
    public string MemberLowId { get; set; } = "";
    public string MemberHighId { get; set; } = "";
    public string AcceptedRequestId { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DisconnectedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class MemberBlock
{
    public long Id { get; set; }
    public string BlockerMemberId { get; set; } = "";
    public string BlockedMemberId { get; set; } = "";
    public string? ReasonCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RemovedAt { get; set; }
}

public sealed class Conversation
{
    public string ConversationId { get; set; } = Guid.NewGuid().ToString("N");
    public string ConnectionId { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset? LastMessageAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class ConversationParticipant
{
    public string ConversationId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? LastReadMessageId { get; set; }
    public DateTimeOffset? MutedUntil { get; set; }
    public DateTimeOffset? LeftAt { get; set; }
}

public sealed class Message
{
    public string MessageId { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string SenderMemberId { get; set; } = "";
    public string MessageType { get; set; } = "TEXT";
    public string? Body { get; set; }
    public DateTimeOffset? ClientSentAt { get; set; }
    public long ServerSequence { get; set; }
    public string ModerationStatus { get; set; } = "PENDING_OR_CLEAR";
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

// storage.file_asset: a private blob and its scan and lifecycle state. Only AVAILABLE once scan_status is CLEAN.
public sealed class FileAsset
{
    public string FileAssetId { get; set; } = "";
    public string CommunityId { get; set; } = "";
    public string? OwnerMemberId { get; set; }
    public string PurposeCode { get; set; } = "CHAT_FILE";
    public string ContainerName { get; set; } = "";
    public string BlobPath { get; set; } = "";
    public string BlobPathHash { get; set; } = "";
    public string FileName { get; set; } = "";
    public string MediaType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string Classification { get; set; } = "CONFIDENTIAL";
    public string ScanStatus { get; set; } = "PENDING";
    public string LifecycleStatus { get; set; } = "UPLOADING";
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

// storage.file_asset_link: attaches a file to a resource, e.g. a chat message (resource_type MESSAGE).
public sealed class FileAssetLink
{
    public long FileAssetLinkId { get; set; }
    public string FileAssetId { get; set; } = "";
    public string ResourceType { get; set; } = "";
    public string ResourceId { get; set; } = "";
    public string RelationshipType { get; set; } = "PRIMARY";
    public string? LinkedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RemovedAt { get; set; }
}

public sealed class MessageReceipt
{
    public string MessageId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// core.profile_field_visibility: who can see one profile field (PRIVATE, MATCHED, CONNECTED or MEMBERS).
public sealed class ProfileFieldVisibility
{
    public string MemberId { get; set; } = "";
    public string FieldCode { get; set; } = "";
    public string Audience { get; set; } = "CONNECTED";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class NotificationPreference
{
    public string MemberId { get; set; } = "";
    public string PurposeCode { get; set; } = "";
    public bool PushEnabled { get; set; } = true;
    public bool EmailEnabled { get; set; }
    public TimeOnly? QuietStartLocal { get; set; }
    public TimeOnly? QuietEndLocal { get; set; }
    public string? TimezoneId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class PrivacyRequest
{
    public string PrivacyRequestId { get; set; } = Guid.NewGuid().ToString("N");
    public string MemberId { get; set; } = "";
    public string CommunityId { get; set; } = "olga";
    public string RequestType { get; set; } = "ACCESS";
    public string Status { get; set; } = "OPEN";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? ResultFileAssetId { get; set; }
    public DateTimeOffset? DeletionPreparedAt { get; set; }
    public DateTimeOffset? AttentionRequiredAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

// consent.privacy_request_task: one domain's work for a privacy request. The database lets a request complete
// only when every task is COMPLETED or EXEMPTED with completed_at and evidence_code.
public sealed class PrivacyRequestTask
{
    public long Id { get; set; }
    public string PrivacyRequestId { get; set; } = "";
    public string DomainCode { get; set; } = "";
    public string ActionType { get; set; } = "";
    public string Status { get; set; } = "PENDING";
    public short AttemptCount { get; set; }
    public string? EvidenceCode { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public long RowVersion { get; set; } = 1;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SyncChange
{
    public long SyncSequence { get; set; }
    public string CommunityId { get; set; } = "olga";
    public string? MemberScopeId { get; set; }
    public string ResourceType { get; set; } = "";
    public string ResourceId { get; set; } = "";
    public string ChangeType { get; set; } = "UPSERT";
    public long? ResourceVersion { get; set; }
    public string? PayloadJson { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddDays(30);
}

// ops.idempotency_record: replay boundary for writes that aren't naturally idempotent.
public sealed class IdempotencyRecord
{
    public string Scope { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string ActorId { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public short? StatusCode { get; set; }
    public string? ResponseRef { get; set; }
    public string? ResponseBody { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
}

// iam.member_device: one app installation. A re-login on the same installation moves it to the new member.
public sealed class MemberDevice
{
    public string DeviceId { get; set; } = "";
    public string MemberId { get; set; } = "";
    public string Platform { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

// notification.push_token: an encrypted APNS/FCM token, unique by its keyed fingerprint.
public sealed class PushToken
{
    public long PushTokenId { get; set; }
    public string DeviceId { get; set; } = "";
    public string Provider { get; set; } = "";
    public byte[] TokenCiphertext { get; set; } = [];
    public string TokenFingerprint { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset? LastSuccessAt { get; set; }
    public DateTimeOffset? InvalidatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class OutboxEvent
{
    public string OutboxEventId { get; set; } = Guid.NewGuid().ToString("N");
    public string AggregateType { get; set; } = "";
    public string AggregateId { get; set; } = "";
    public string EventType { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
}

public sealed class DomainException(string code, int statusCode = 400) : Exception(code)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
    // Extra fields for the client, returned as "details" in the error body.
    public object? Details { get; init; }
}

public sealed class MemberReport
{
    public string ReportId { get; set; } = Guid.NewGuid().ToString("N");
    public string ReporterMemberId { get; set; } = "";
    public string ReportedMemberId { get; set; } = "";
    public string? ResourceType { get; set; }
    public string? ResourceId { get; set; }
    public string Category { get; set; } = "";
    public string? Description { get; set; }
    public string Status { get; set; } = "OPEN";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}

public sealed class ModerationCase
{
    public string ModerationCaseId { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceType { get; set; } = "MEMBER_REPORT";
    public string CommunityId { get; set; } = "olga";
    public string? SourceId { get; set; }
    public string? SubjectMemberId { get; set; }
    public string? ResourceType { get; set; }
    public string? ResourceId { get; set; }
    public string Priority { get; set; } = "NORMAL";
    public string Status { get; set; } = "OPEN";
    public string? AssignedTo { get; set; }
    public string? AssignedAdminPrincipalId { get; set; }
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public long RowVersion { get; set; } = 1;
}
