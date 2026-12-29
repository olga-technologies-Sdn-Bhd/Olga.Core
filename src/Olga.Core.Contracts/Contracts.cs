using System.Text.Json.Serialization;

namespace Olga.Core.Contracts;

public sealed record ApiError(
    string Code,
    string Message,
    string CorrelationId,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null,
    string? StackTrace = null,
    object? Details = null);
// details of 409 MEMBER_DELETION_PENDING: when the open deletion request is due to complete.
public sealed record DeletionPendingDetails(DateTimeOffset? DueAt);
public sealed record MemberCreateRequest(
    string DisplayName,
    string? Email = null,
    string? Phone = null,
    string? Headline = null,
    string? ProfessionalSummary = null,
    string? RoleCategory = null,
    string Locale = "en",
    string Visibility = "MEMBERS",
    string? PhoneVerificationToken = null);
public sealed record MemberRegistrationResponse(string MemberId, string? EmailHint, string? PhoneHint, string ProfileStatus, string ETag, string? SessionToken = null, DateTimeOffset? SessionExpiresAt = null);
public sealed record MemberLookupRequest(string? Email);
public sealed record PhoneMemberLookupRequest(string? Phone, string? VerificationToken);
public sealed record MemberLookupResponse(string MemberId, string DisplayName, string ProfileStatus, string ETag, bool? EmailVerified = null, bool? PhoneVerified = null, string? SessionToken = null, DateTimeOffset? SessionExpiresAt = null)
{
    public string? SocialProvider { get; init; }
}
public sealed record LinkVerifiedEmailRequest(string Email, string Phone, string PhoneVerificationToken);
public sealed record MemberContactProof(string Provider, string Value, string VerificationToken);
public sealed record MemberContactUpdateRequest(MemberContactProof Current, MemberContactProof Contact);
public sealed record PhoneVerificationStartRequest(string? Phone, string Channel = "sms");
public sealed record PhoneVerificationStartResponse(string Status);
public sealed record PhoneVerificationCheckRequest(string? Phone, string? Code);
public sealed record PhoneVerificationCheckResponse(string VerificationToken, DateTimeOffset ExpiresAt);
// display_name is null when another member reads a profile they aren't connected to.
// email_hint and phone_hint are the member's own masked contact details: set only on /v1/me/profile, never for another member.
public sealed record ProfileResponse(string MemberId, string? DisplayName, string? Headline, string? ProfessionalSummary, string? RoleCategory, string ProfileStatus, string Visibility, decimal CompletenessScore, string ETag, DateTimeOffset UpdatedAt, string? ProfileImageUrl = null, string? ProfileImageStatus = null, string? EmailHint = null, string? PhoneHint = null, IReadOnlyList<MemberIndustryResponse>? Industries = null, string? IndustryQuestionnaireStatus = null, MemberIntentSummary? Intent = null, ProfessionalDetails? ProfessionalDetails = null, IReadOnlyList<ProfileOffering>? Offerings = null, bool? EmailVerified = null, bool? PhoneVerified = null, bool? MatchingReady = null);
// The member's latest live intent, shown on their profile only to themself or, when they allow it, to connected members.
public sealed record MemberIntentSummary(string Text, DateTimeOffset UpdatedAt);
// Who can see a profile field. A field with no saved row uses its default audience; its ETag is then "0".
public sealed record FieldVisibilityResponse(string FieldCode, string Audience, DateTimeOffset? UpdatedAt, string ETag);
public sealed record FieldVisibilityPage(IReadOnlyList<FieldVisibilityResponse> Items, string ETag);
public sealed record FieldVisibilityUpdateRequest(string? Audience);
public sealed record ProfileImageUploadResponse(string ImageId, string Status, string ETag);
public sealed record ProfessionalDetails(string? RoleTitle, string? Organization, string? Industry, string? City, string? Stage, string? CustomerSegments, IReadOnlyList<string>? TargetMarkets, string? Country = null, string? MemberType = null, string? Function = null, string? Seniority = null, IReadOnlyList<string>? CurrentMarkets = null, string? Expertise = null, string? BuyingRemit = null, string? BuyingAuthority = null, string? InvestmentSectors = null, string? InvestmentStages = null, string? InvestmentRange = null);
public sealed record ProfileOffering(string OfferingId, string Description, string? Name = null, string? Industry = null, string? BuyerIndustries = null, IReadOnlyList<string>? Markets = null, string? VentureId = null, IReadOnlyList<string>? TargetMarkets = null);
public sealed record ProfileUpdateRequest(string DisplayName, string? Headline, string? ProfessionalSummary, string? RoleCategory, string Visibility = "MEMBERS", ProfessionalDetails? ProfessionalDetails = null, IReadOnlyList<ProfileOffering>? Offerings = null);
public sealed record IndustryResponse(string Code, string Name, int SortOrder);
public sealed record MemberIndustryResponse(string Code, string Name, bool IsPrimary, string? CustomName = null);
public sealed record ProfileQuestionResponse(string QuestionId, string Code, int Version, string Prompt, string AnswerType, bool IsRequired, int SortOrder, System.Text.Json.JsonElement Configuration);
public sealed record IndustryQuestionnaireResponse(string QuestionnaireId, int DefinitionVersion, IndustryResponse Industry, IReadOnlyList<ProfileQuestionResponse> Questions);
public sealed record QuestionAnswerRequest(string QuestionId, System.Text.Json.JsonElement Value);
public sealed record IndustrySelectionRequest(string Code, string? CustomName = null);
public sealed record IndustryQuestionnaireSubmitRequest(string SectorCode, int DefinitionVersion, IReadOnlyList<QuestionAnswerRequest> Answers, string Status = "COMPLETED", string? CustomIndustryName = null, IReadOnlyList<IndustrySelectionRequest>? AdditionalIndustries = null);
public sealed record IndustryQuestionnaireSubmissionResponse(string ResponseId, string Status, string SectorCode, int DefinitionVersion, string ProfileETag, string ResponseETag, DateTimeOffset UpdatedAt);
public sealed record SavedQuestionAnswerResponse(string QuestionId, System.Text.Json.JsonElement Value);
public sealed record MemberIndustryQuestionnaireResponse(IndustryQuestionnaireResponse Definition, string? ResponseId, string Status, IReadOnlyList<SavedQuestionAnswerResponse> Answers, string ProfileETag, string? ResponseETag);
public sealed record ConsentRequest(string PurposeCode, string PolicyVersion, string Decision, string CaptureChannel = "MOBILE", object? Evidence = null);
public sealed record ConsentResponse(long MemberConsentId, string PolicyId, string PurposeCode, string PolicyVersion, string Decision, DateTimeOffset CapturedAt, DateTimeOffset? WithdrawnAt);
// check_in_required gates matching eligibility only; it does not gate registration or Live Mode.
public sealed record EventResponse(string EventId, string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, bool LiveModeEnabled, bool CheckInRequired, string? Venue, int AttendeeCount, int LiveCount, bool? IsRegistered = null, string? RegistrationStatus = null, string? RegistrationETag = null, string? HostMemberId = null, short? Capacity = null, string? Theme = null, string? VenuePackage = null, int? RemainingSeats = null, string? Description = null, string? VenueId = null, string? CancellationReason = null, DateTimeOffset? HistoryAt = null);
public sealed record EventHistoryPage(IReadOnlyList<EventResponse> Items, string? NextCursor);
// A venue as members see it: where it is, how many members are live there now, and its events still to come.
public sealed record VenueResponse(string VenueId, string Name, string? City, string? Region, string CountryCode, int MembersHereNow, int UpcomingEventCount, EventResponse? NextEvent, VenueDetails? Details = null);
// One item of the member's Updates feed (GET /v1/me/updates). Kind is COMMIT_RECEIVED (someone
// wants to meet; the sender stays unnamed until accepted), CONNECTED (a new connection), EVENT_NOW
// or EVENT_UPCOMING. Built on each request from existing data.
public sealed record MemberUpdateResponse(string UpdateId, string Kind, DateTimeOffset OccurredAt, string Title, string? Detail, string? MemberId = null, string? EventId = null, string? RequestId = null, string? ConversationId = null);
public sealed record VenueDetailResponse(string VenueId, string Name, string? City, string? Region, string CountryCode, int MembersHereNow, IReadOnlyList<EventResponse> Events, VenueDetails? Details = null);
// Blinded attendee card: no name, email or phone until members connect.
public sealed record EventAttendeeResponse(string MemberId, string? Headline, string? RoleCategory);
public sealed record EventAttendeesResponse(IReadOnlyList<EventAttendeeResponse> Attendees, int Total);
public sealed record RegistrationResponse(string EventId, string MemberId, string Status, DateTimeOffset RegisteredAt, DateTimeOffset? CheckedInAt = null);
// token is read from the venue QR code.
public sealed record EventCheckInRequest(string Token);
// qr_payload is what the venue QR code encodes; the app reads event_id and token from it.
public sealed record AdminEventCheckInQrResponse(string EventId, string Token, string QrPayload, DateTimeOffset OpensAt, DateTimeOffset ClosesAt);
public sealed record AdminEventCheckInCodeResponse(string PngBase64, DateTimeOffset OpensAt, DateTimeOffset ClosesAt);
// attendance is REGISTERED, CHECKED_IN or NO_SHOW (registered but not checked in once the event has ended).
// matches is null when NLP match data cannot be read.
public sealed record AdminEventReportAttendee(string MemberId, string? DisplayName, string? Headline, string Attendance, DateTimeOffset RegisteredAt, DateTimeOffset? CheckedInAt,
    int CommitsSent, int CommitsReceived, int ConnectionsMade, int? Matches);
public sealed record AdminEventReportResponse(string EventId, string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool Ended,
    int Registrations, int CheckIns, int NoShows, int CommitsSent, int ConnectionsMade, int? Matches, DateTimeOffset GeneratedAt, IReadOnlyList<AdminEventReportAttendee> Attendees);
public sealed record LiveStatusResponse(bool Paused, string CommitFrom, DateTimeOffset? GeneralUntil,
    LiveModeResponse[] Sessions, string ETag, DateTimeOffset ServerTime, bool PrivacyInitialized = false, string? GeneralShareId = null);
public sealed record LivePreferenceUpdate(bool Paused, string CommitFrom);
public sealed record ShareIntentRequest(string IntentId, DateTimeOffset Until, string? ShareId = null);
public sealed record PrimaryIntentStatus(string Status, string? VentureId = null, string? OfferText = null,
    string? WantText = null, string[]? Tags = null, string? ETag = null);
public sealed record LiveModeRequest(int DurationMinutes = 60);
// Adds duration_minutes (5-120) to active_until, bounded by event end and two hours from activation.
public sealed record LiveModeExtendRequest(int DurationMinutes, string? SessionId = null);
public sealed record LiveModeResponse(string SessionId, string EventId, string Status, DateTimeOffset ActiveUntil, string? ETag = null);
public sealed record PresenceRequest(string CoarseCell, DateTimeOffset ObservedAt, string Source = "FOREGROUND_GEO");
// A Commit is a connection request with context_id = event_id: a short meeting in that room.
// where.type: THEIR_CHOICE or SPOT (with spot_id); when: NOW, IN_10_MIN, NEXT_BREAK or AFTER_SESSION.
public sealed record CommitPlanWhere(string Type, string? SpotId = null);
public sealed record CommitPlan(CommitPlanWhere? Where, string? When);
public sealed record ConnectionRequestCreate(string RecipientMemberId, int ExpiresInDays = 14, string? ContextId = null, long? MatchResultId = null, string? Note = null, CommitPlan? Plan = null, string? NearbyId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FromPhoneContact = false);
// commits_remaining is set for Commits only.
public sealed record ConnectionRequestResponse(string RequestId, string SenderMemberId, string RecipientMemberId, string Status, DateTimeOffset ExpiresAt, int? CommitsRemaining = null);
public sealed record ConnectionDecisionRequest(string Decision);
// display_name is the other member's name, returned once the request is accepted.
public sealed record ConnectionResponse(string ConnectionId, string MemberId, string Status, string ConversationId, string? DisplayName = null,
    string? ConnectionSource = null, string? EventId = null, string? EventName = null, DateTimeOffset? ConnectedAt = null,
    string? EventVenue = null, string? EventVenueCity = null);
// where is the spot label, or THEIR_CHOICE.
public sealed record CommitPlanResponse(string Where, string When, string? SpotId = null, string? EventId = null);
public sealed record CommitEventSummary(string EventId, string Name);
// Before Accept the sender is described only by role: never name, photo, contact details or member ID.
public sealed record CommitSenderSummary(string? Headline, string? RoleCategory, string? Want = null, decimal? Score = null);
public sealed record NearbyDeliveryResponse(bool Allowed);
public sealed record NearbyDecisionResponse(string RequestId, string? NearbyId, string Status, string? DisplayName);
// A general request (sent without an event) has context_id, event and plan null, and carries the sender's note instead.
public sealed record IncomingCommitResponse(string RequestId, string? ContextId, CommitEventSummary? Event, CommitPlanResponse? Plan, CommitSenderSummary Sender, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, string? Note = null, string? NearbyId = null);
// display_name and conversation_id are present only once ACCEPTED.
public sealed record CommitRecipientSummary(string? Headline, string? RoleCategory, string? DisplayName = null);
// status is only PENDING, ACCEPTED or EXPIRED: a decline looks like PENDING until it expires.
// A general request (sent without an event) has context_id, event and plan null, and carries the sender's own note.
public sealed record OutgoingCommitResponse(string RequestId, string? ContextId, CommitEventSummary? Event, CommitPlanResponse? Plan, CommitRecipientSummary Recipient, string Status, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, string? ConversationId = null, string? Note = null);
public sealed record CommitQuotaResponse(int Limit, int Used, int Remaining);
public sealed record MeetingSpotResponse(string SpotId, string Label);
public sealed record BlockRequest(string MemberId);
// A member's own block list: the blocker knows who they blocked, so the name is included.
public sealed record BlockedMemberResponse(string MemberId, string? DisplayName, DateTimeOffset BlockedAt);
// message_type FILE needs file_asset_id from POST /v1/conversations/{id}/attachments; body is then an optional caption.
public sealed record MessageCreateRequest(string MessageId, string? Body, string MessageType = "TEXT", DateTimeOffset? ClientSentAt = null, string? FileAssetId = null);
// A sent file. media_type is detected from the file itself: image/jpeg, image/png, image/webp, application/pdf, audio/mp4 or audio/aac.
public sealed record MessageAttachment(string FileAssetId, string MediaType, long SizeBytes, string FileName);
public sealed record ChatAttachmentUploadResponse(string FileAssetId, string MediaType, long SizeBytes, string FileName);
// A deleted message keeps its place in the conversation with a null body and deleted_at set.
// attachment is set on a FILE message until it is deleted; the file itself comes from GET /v1/messages/{id}/attachment.
public sealed record MessageResponse(string MessageId, string ConversationId, string SenderMemberId, string MessageType, string? Body, long ServerSequence, string ModerationStatus, DateTimeOffset CreatedAt, DateTimeOffset? DeletedAt = null, MessageAttachment? Attachment = null);
public sealed record MessageHistoryResponse(IReadOnlyList<MessageResponse> Items, string? NextCursor, bool HasMore);
// Category: SPAM, HARASSMENT, INAPPROPRIATE, SCAM or OTHER.
public sealed record MessageReportRequest(string Category, string? Description = null);
// Category: SPAM, HARASSMENT, INAPPROPRIATE, FAKE_PROFILE or OTHER. resource_type: PROFILE, REQUEST or MESSAGE (optional).
public sealed record MemberReportRequest(string Category, string? Description = null, string? ResourceType = null, string? ResourceId = null);
// Never carries the reported member's name or other details.
// Reports the sender of an incoming Commit without naming them.
public sealed record CommitReportRequest(string Category, string? Description = null);
public sealed record MemberReportResponse(string ReportId, string Category, string Status, DateTimeOffset CreatedAt);
public sealed record MessageReportResponse(string ReportId, string MessageId, string Category, string Status, DateTimeOffset CreatedAt);
// The other member is named here because only connected members share a conversation.
// plan is the accepted Commit's meeting plan, when the conversation came from a Commit.
// other_delivered_through_sequence / other_read_through_sequence: the highest server_sequence of my messages the other
// member has received / read; my messages at or below it count as delivered / read. Null until the first receipt.
public sealed record ConversationResponse(string ConversationId, string ConnectionId, string Status, string MemberId, string? DisplayName, string? Headline, string? RoleCategory, MessageResponse? LastMessage, int UnreadCount, DateTimeOffset LastActivityAt, bool CanSend, DateTimeOffset? MutedUntil = null, CommitPlanResponse? Plan = null, long? OtherDeliveredThroughSequence = null, long? OtherReadThroughSequence = null);
public sealed record ConversationListResponse(IReadOnlyList<ConversationResponse> Items, string? NextCursor, bool HasMore);
// Marks every message from the other member up to and including this one as read.
public sealed record ConversationReadRequest(string LastReadMessageId);
// MutedUntil null unmutes; otherwise it must be in the future.
public sealed record ConversationMuteRequest(DateTimeOffset? MutedUntil);
public sealed record MessageReceiptRequest(DateTimeOffset? DeliveredAt = null, DateTimeOffset? ReadAt = null);
public sealed record MessageReceiptResponse(string MessageId, string MemberId, DateTimeOffset? DeliveredAt, DateTimeOffset? ReadAt, DateTimeOffset UpdatedAt);
// platform: IOS or ANDROID. push_provider (APNS or FCM) and push_token go together; leave both out to register the device only.
public sealed record DeviceRegistrationRequest(string Platform, string AppVersion, string? PushProvider = null, string? PushToken = null);
// The push token is never returned; push_enabled says whether the device has an active one.
public sealed record DeviceResponse(string DeviceId, string Platform, string AppVersion, string Status, bool PushEnabled, DateTimeOffset LastSeenAt);
public sealed record NotificationPreferenceRequest(string PurposeCode, bool PushEnabled, bool EmailEnabled, TimeOnly? QuietStartLocal = null, TimeOnly? QuietEndLocal = null, string? TimezoneId = null);
public sealed record NotificationPreferenceResponse(string PurposeCode, bool PushEnabled, bool EmailEnabled, TimeOnly? QuietStartLocal, TimeOnly? QuietEndLocal, string? TimezoneId, string ETag, DateTimeOffset UpdatedAt);
public sealed record PrivacyRequestCreate(string RequestType, bool Confirmed = false, MemberContactProof? Proof = null);
public sealed record PrivacyRequestResponse(string PrivacyRequestId, string RequestType, string Status, DateTimeOffset CreatedAt, DateTimeOffset? DueAt, string? DisplayStatus = null);
// GET /v1/me/export: the member's own data only. Another member is named only while connected; contact details are masked hints.
public sealed record DataExportResponse(
    DateTimeOffset ExportedAt,
    string MemberId,
    ProfileResponse? Profile,
    IReadOnlyList<ExportIntent> Intents,
    IReadOnlyList<ExportRegistration> EventRegistrations,
    IReadOnlyList<ExportRequest> CommitsSent,
    IReadOnlyList<ExportRequest> CommitsReceived,
    IReadOnlyList<ExportConnection> Connections,
    IReadOnlyList<ExportMessage> Messages,
    IReadOnlyList<ExportConsent> Consents,
    IReadOnlyList<PrivacyRequestResponse> PrivacyRequests,
    IReadOnlyList<ExportIndustryQuestionnaire>? IndustryQuestionnaires = null,
    IReadOnlyList<ExportContact>? Contacts = null,
    IReadOnlyList<ExportMessage>? ReceivedMessages = null);
// Imported contact identifiers are lookup hashes. Export only the retained, owner-visible fields.
public sealed record ExportContact(string ContactRecordId, string DisplayName, string? JobTitle, string? Company, string? Industry, string? City, bool HasEmail, bool HasPhone, string? ContactMemberId = null);
public sealed record ExportIntent(string IntentId, string ContextId, string IntentType, string Text, string Status, string? Category, string? Industry, string? Geography, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);
public sealed record ExportRegistration(string EventId, string? EventName, string Status, DateTimeOffset RegisteredAt, DateTimeOffset? CheckedInAt);
// event_id is set for Commits and null for plain connection requests. A sent Commit's DECLINED shows as PENDING, then EXPIRED, as in the app.
public sealed record ExportRequest(string RequestId, string? EventId, string Status, CommitPlanResponse? Plan, string? Note, string? MemberId, string? DisplayName, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
public sealed record ExportConnection(string ConnectionId, string Status, string? MemberId, string? DisplayName, DateTimeOffset ConnectedAt, DateTimeOffset? DisconnectedAt, string? ConversationId = null);
// A deleted message has a null body. Sent and received messages are exported separately.
public sealed record ExportMessage(string MessageId, string ConversationId, string MessageType, string? Body, DateTimeOffset CreatedAt, DateTimeOffset? DeletedAt);
public sealed record ExportConsent(string PurposeCode, string PolicyVersion, string Decision, DateTimeOffset CapturedAt, DateTimeOffset? WithdrawnAt);
public sealed record ExportIndustryQuestionnaire(string ResponseId, string SectorCode, int DefinitionVersion, string Status, DateTimeOffset? CompletedAt, IReadOnlyList<ExportQuestionAnswer> Answers);
public sealed record ExportQuestionAnswer(string QuestionId, string QuestionCode, System.Text.Json.JsonElement Value, DateTimeOffset UpdatedAt);
public sealed record SyncItem(long Sequence, string ResourceType, string ResourceId, string ChangeType, long? ResourceVersion, object? Payload, DateTimeOffset OccurredAt);
public sealed record SyncResponse(IReadOnlyList<SyncItem> Items, string? NextCursor, bool HasMore);
public sealed record AdminEventCreateRequest(string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Description = null, string? VenueId = null, bool LiveModeEnabled = true, bool Publish = false, string? HostMemberId = null, short? Capacity = null, short? MinAttendees = null, string? Theme = null, string? VenuePackageId = null, string? CustomVenueText = null);
public sealed record AdminEventUpdateRequest(string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Description = null, string? VenueId = null, bool LiveModeEnabled = true, short? Capacity = null, short? MinAttendees = null, string? Theme = null, string? VenuePackageId = null, string? CustomVenueText = null);
public sealed record AdminEventResponse(string EventId, string CommunityId, string Name, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, bool LiveModeEnabled, bool CheckInRequired, string? VenueId, string? Venue, int AttendeeCount, int LiveCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string ETag = "", string? HostMemberId = null, string Origin = "ADMIN", short? Capacity = null, short? MinAttendees = null, string? Theme = null, string? VenuePackageId = null, string? VenuePackage = null, string? CustomVenueText = null, string? CancellationReason = null);
public sealed record AdminEventCancelRequest(string? Reason);
public sealed record AdminEventReopenRequest(DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Reason);
public sealed record AdminLiveSessionEndReceipt(bool Ended);
public sealed record AdminEventMatchingPolicyUpdateRequest(bool CheckInRequired);
public sealed record VenueDetails(string? VenueType, string[] Cuisines, string? Description, string? Locality, string? Address, double? Latitude, double? Longitude);
public sealed record AdminVenueDetails(string? VenueType, string[]? Cuisines, string? Description, string? VenueGroup, string? Locality, string? Address, double? Latitude, double? Longitude, string? ContactPhone);
public sealed record AdminVenueCreateRequest(string Name, string CountryCode, string TimezoneId, string? City = null, string? Region = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AdminVenueDetails? Details = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Availability = null);
// Details is a complete profile replacement when supplied; omission preserves existing venue metadata.
public sealed record AdminVenueUpdateRequest(string Name, string CountryCode, string TimezoneId, string? City, string? Region, string Status, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AdminVenueDetails? Details = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Availability = null);
public sealed record AdminVenueResponse(string VenueId, string Name, string CountryCode, string? Region, string? City, string TimezoneId, string Status, DateTimeOffset CreatedAt, string ETag = "", AdminVenueDetails? Details = null, string Availability = "COMMUNITY", string? OwnerCommunityId = null, bool AvailableForBooking = true);
public sealed record VenueOverlapResponse(bool HasOverlap);
public sealed record AdminVenuePackageCreateRequest(string VenueId, string Name, string? Description, int PriceMinor, string Currency, short MinGuests, short MaxGuests);
public sealed record AdminVenuePackageUpdateRequest(string Name, string? Description, int PriceMinor, string Currency, short MinGuests, short MaxGuests, string Status);
public sealed record VenuePackageResponse(string VenuePackageId, string VenueId, string Name, string? Description, int PriceMinor, string Currency, short MinGuests, short MaxGuests, string Status, string ETag);
public sealed record HostedVenueOption(string VenueId, string Name, string? City, string TimezoneId, IReadOnlyList<VenuePackageResponse> Packages, VenueDetails? Details = null);

public sealed record HostedEventCreateRequest(string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Description = null, string? VenueId = null, short? Capacity = null, short? MinAttendees = null, string? Theme = null, string? VenuePackageId = null, string? CustomVenueText = null);
public sealed record HostedEventUpdateRequest(string Name, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Description = null, string? VenueId = null, short? Capacity = null, short? MinAttendees = null, string? Theme = null, string? VenuePackageId = null, string? CustomVenueText = null);
public sealed record HostedEventInvitationRequest(IReadOnlyList<string> MemberIds);
public sealed record HostedEventResponse(string EventId, string CommunityId, string Name, string? Description,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, bool LiveModeEnabled, bool CheckInRequired,
    string? VenueId, string? Venue, int AttendeeCount, int LiveCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string ETag, string? HostMemberId, string Origin, short? Capacity, short? MinAttendees, string? Theme,
    string? VenuePackageId, string? VenuePackage, string? CustomVenueText);
public sealed record HostedEventInvitationResponse(string EventId, string MemberId, string Status, string ETag);
public sealed record HostedEventDashboardResponse(string EventId, int Invited, int Confirmed, int Declined, int Cancelled, short? Capacity, short? MinAttendees, bool MinimumReached, IReadOnlyList<HostedEventInvitationResponse> Invitations);
public sealed record AdminStatsResponse(int TotalMembers, int ActiveMembers, int UpcomingEvents, int OpenReports, int PendingPrivacyRequests, int ConnectionsLast7Days);
public sealed record AdminMemberResponse(string MemberId, string DisplayName, string? Headline, string? RoleCategory, string ProfileStatus, string Visibility, decimal CompletenessScore, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string ETag = "", string? Organization = null, string? Industry = null, string? City = null, int? OfferingCount = null, bool? MatchingReady = null, bool? EmailVerified = null, bool? PhoneVerified = null);
public sealed record AdminMemberStatusRequest(string ProfileStatus, string? Reason = null);
public sealed record AdminReportResponse(string ReportId, string SourceType, string? SubjectMemberId, string? SubjectDisplayName, string? ResourceType, string? ResourceId, string Priority, string Status, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, string ETag = "", string? AssignedAdminPrincipalId = null, DateTimeOffset? EscalatedAt = null, string? AssignedAdminName = null);
public sealed record AdminReportWorkflowRequest(string Action, string? Reason);
public sealed record AdminStatusRequest(string Status, string? Reason = null);
public sealed record AdminConsentPolicyCreateRequest(string PurposeCode, string Version, DateTimeOffset? EffectiveFrom = null, string Locale = "en", string? Text = null, string? ContentHash = null);
public sealed record AdminConsentPolicyResponse(string PolicyId, string PurposeCode, string Version, string Locale, string ContentHash, DateTimeOffset EffectiveFrom, DateTimeOffset? RetiredAt, string Status);
public sealed record ActiveConsentPolicyResponse(string PolicyId, string PurposeCode, string Version, string Locale, string ContentHash, DateTimeOffset EffectiveFrom, string? CurrentDecision, DateTimeOffset? DecisionCapturedAt);
public sealed record AdminPrivacyTaskResponse(string DomainCode, string ActionType, string Status, short AttemptCount, string? EvidenceCode, string? LastErrorCode, DateTimeOffset? CompletedAt, DateTimeOffset? NextAttemptAt = null);
public sealed record AdminPrivacyRequestResponse(string PrivacyRequestId, string MemberId, string RequestType, string Status, DateTimeOffset CreatedAt, DateTimeOffset? DueAt, DateTimeOffset? VerifiedAt, DateTimeOffset? CompletedAt, string ETag = "", bool CanComplete = false, DateTimeOffset? ExportGeneratedAt = null, string? MemberDisplayName = null, IReadOnlyList<AdminPrivacyTaskResponse>? Tasks = null, bool NeedsAttention = false, DateTimeOffset? AttentionRequiredAt = null, string? DisplayStatus = null);
public sealed record AdminCommunityResponse(string CommunityId, string Name, string Status, string DefaultLocale, string ETag = "");
public sealed record AdminCommunityUpdateRequest(string? Name, string? DefaultLocale);
public sealed record AdminPage<T>(IReadOnlyList<T> Items, string? NextCursor);
public sealed record AdminCommunityCreateRequest(string? CommunityId, string? Name, string? DefaultLocale);
public sealed record AdminContextResponse(
    string ActorId,
    string DisplayName,
    bool IsPlatformAdmin,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<AdminCommunityResponse> Communities);
public sealed record AdminAuditEventResponse(long AuditEventId, string Action, string? ActorId, string? ResourceType, string? ResourceId, DateTimeOffset OccurredAt, string? CorrelationId = null);
// Live-ops: a member live in the event now. activated_at is when the session started.
public sealed record AdminLiveSessionResponse(string MemberId, string? DisplayName, string SessionId, DateTimeOffset ActivatedAt, DateTimeOffset ActiveUntil);
public sealed record EventStaffSummaryResponse(string EventId, string Name, int RegisteredCount, int CheckedInCount, int LiveCount);
// no_show is true once the event has ended for a member still only REGISTERED.
public sealed record AdminAttendeeResponse(string MemberId, string DisplayName, string? Headline, string Status, DateTimeOffset RegisteredAt, DateTimeOffset? CheckedInAt, bool IsLive, bool NoShow = false);
