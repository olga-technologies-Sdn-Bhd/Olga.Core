using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class SocialCapitalServiceTests
{
    private const string Owner = "mem_owner";
    private const string InvitationId = "0123456789ABCDEF";
    private static readonly string Token = new('A', 64);

    [Fact]
    public async Task Contact_list_rejects_limits_outside_1_to_100()
    {
        var (service, repository) = Create();

        Assert.Equal("CONTACT_QUERY_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.ListContactsAsync(Owner, null, 0, default))).Code);
        Assert.Equal("CONTACT_QUERY_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.ListContactsAsync(Owner, null, 101, default))).Code);
        await service.ListContactsAsync(Owner, "cursor", 100, default);
        Assert.Equal(("ListContacts", Owner, "cursor"), repository.Calls.Single());
    }

    [Fact]
    public async Task Invite_batch_detail_is_404_when_the_owner_has_no_such_batch()
    {
        var (service, _) = Create();

        var missing = await Assert.ThrowsAsync<DomainException>(() => service.GetInviteBatchAsync(Owner, "batch_unknown", default));
        var invalid = await Assert.ThrowsAsync<DomainException>(() => service.GetInviteBatchAsync(Owner, new string('b', 65), default));

        Assert.Equal(("INVITE_BATCH_NOT_FOUND", 404), (missing.Code, missing.StatusCode));
        Assert.Equal("INVITE_BATCH_INVALID", invalid.Code);
    }

    [Theory]
    [InlineData("short", 14, "key", "INVITATION_RESEND_INVALID")]
    [InlineData(InvitationId, 0, "key", "INVITATION_RESEND_INVALID")]
    [InlineData(InvitationId, 31, "key", "INVITATION_RESEND_INVALID")]
    [InlineData(InvitationId, 14, "", "IDEMPOTENCY_KEY_REQUIRED")]
    public async Task Resend_validates_id_expiry_and_idempotency_key(string invitationId, int expiresInDays, string idempotencyKey, string code)
    {
        var (service, _) = Create();

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ResendInvitationAsync(Owner, invitationId, new(expiresInDays), idempotencyKey, default));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task Resend_and_pending_accept_pass_a_lowercase_invitation_id()
    {
        var (service, repository) = Create();

        await service.ResendInvitationAsync(Owner, InvitationId, new(), "key", default);
        await service.AcceptPendingInvitationAsync("mem_invitee", InvitationId, "key", default);

        Assert.All(repository.Calls, call => Assert.Equal(InvitationId.ToLowerInvariant(), call.Argument));
    }

    [Fact]
    public async Task Pending_accept_rejects_malformed_ids_as_not_found_and_requires_an_idempotency_key()
    {
        var (service, _) = Create();

        var malformed = await Assert.ThrowsAsync<DomainException>(() => service.AcceptPendingInvitationAsync("mem_invitee", "not-an-id", "key", default));
        var noKey = await Assert.ThrowsAsync<DomainException>(() => service.AcceptPendingInvitationAsync("mem_invitee", InvitationId, " ", default));

        Assert.Equal(("INVITATION_NOT_FOUND", 404), (malformed.Code, malformed.StatusCode));
        Assert.Equal("IDEMPOTENCY_KEY_REQUIRED", noKey.Code);
    }

    [Fact]
    public async Task Open_requires_a_64_hex_token_and_passes_it_lowercase()
    {
        var (service, repository) = Create();

        var invalid = await Assert.ThrowsAsync<DomainException>(() => service.OpenInvitationAsync("mem_invitee", "zz", default));
        await service.OpenInvitationAsync("mem_invitee", Token, default);

        Assert.Equal("INVITATION_TOKEN_INVALID", invalid.Code);
        Assert.Equal(("OpenInvitation", "mem_invitee", Token.ToLowerInvariant()), repository.Calls.Single());
    }

    [Fact]
    public async Task Revoke_treats_malformed_ids_as_not_found_and_passes_a_lowercase_id()
    {
        var (service, repository) = Create();

        var malformed = await Assert.ThrowsAsync<DomainException>(() => service.RevokeInvitationAsync(Owner, "nope", default));
        await service.RevokeInvitationAsync(Owner, InvitationId, default);

        Assert.Equal(("INVITATION_NOT_FOUND", 404), (malformed.Code, malformed.StatusCode));
        Assert.Equal(("RevokeInvitation", Owner, InvitationId.ToLowerInvariant()), repository.Calls.Single());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Delete_contact_rejects_a_blank_or_oversized_link_id(string linkId)
    {
        var (service, repository) = Create();

        Assert.Equal("CONTACT_LINK_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.DeleteContactAsync(Owner, linkId, default))).Code);
        Assert.Equal("CONTACT_LINK_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.DeleteContactAsync(Owner, new string('l', 65), default))).Code);
        Assert.Empty(repository.Calls);
    }

    [Theory]
    [InlineData(null, "30d", 30)]
    [InlineData(" 90D ", "90d", 90)]
    [InlineData("1y", "1y", 365)]
    public async Task Sci_history_counts_the_range_back_from_today_inclusive(string? range, string key, int days)
    {
        var (service, repository) = Create();

        var history = await service.GetSciHistoryAsync(Owner, range, default);

        var from = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1 - days);
        Assert.Equal((key, from), (history.Range, history.From));
        Assert.Equal(("SciHistory", Owner, from.ToString("yyyy-MM-dd")), repository.Calls.Single());
        Assert.Equal(new SciHistoryPoint(from, 1, 2), Assert.Single(history.Points));
    }

    [Theory]
    [InlineData("7d")]
    [InlineData("all")]
    public async Task Sci_history_rejects_an_unknown_range(string range)
    {
        var (service, repository) = Create();

        Assert.Equal("SCI_QUERY_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.GetSciHistoryAsync(Owner, range, default))).Code);
        Assert.Empty(repository.Calls);
    }

    [Fact]
    public async Task Matching_contacts_sends_only_hashes_and_skips_values_that_cannot_match()
    {
        var (service, repository) = Create();
        var protector = new AesIdentityProtector(new byte[32]);

        await service.MatchContactsAsync(Owner, new([new("a", "Person@Example.com", "+60123456789"), new("b", null, "not a phone"), new("c")]), default);

        Assert.Equal([("a", "EMAIL", protector.EmailLookupHash("person@example.com")), ("a", "PHONE", protector.PhoneLookupHash("+60123456789"))],
            repository.Identities.Select(x => (x.Ref, x.IdentifierType, x.Hash)));
    }

    [Fact]
    public async Task Matching_contacts_rejects_empty_oversized_and_duplicate_requests()
    {
        var (service, repository) = Create();
        ContactMatchRequest[] invalid =
        [
            new([]),
            new(Enumerable.Range(0, 501).Select(x => new ContactMatchItem($"r{x}", "a@example.com")).ToArray()),
            new([new("same", "a@example.com"), new("same", "b@example.com")]),
            new([new("", "a@example.com")])
        ];

        foreach (var request in invalid)
            Assert.Equal("CONTACT_MATCH_INVALID", (await Assert.ThrowsAsync<DomainException>(() => service.MatchContactsAsync(Owner, request, default))).Code);
        Assert.Empty(repository.Identities);
    }

    private static (SocialCapitalService Service, RecordingRepository Repository) Create()
    {
        var repository = new RecordingRepository();
        return (new SocialCapitalService(repository, new AesIdentityProtector(new byte[32])), repository);
    }

    private sealed class RecordingRepository : ISocialCapitalRepository
    {
        public List<(string Method, string Member, string? Argument)> Calls { get; } = [];
        public IReadOnlyList<ContactIdentityHash> Identities { get; private set; } = [];
        private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

        public Task<ContactMatchListResponse> MatchContactsAsync(string memberId, IReadOnlyList<ContactIdentityHash> identities, CancellationToken ct)
        { Identities = identities; return Task.FromResult(new ContactMatchListResponse([], [])); }

        public Task<ImportedContactPage> ListContactsAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct)
        { Calls.Add(("ListContacts", ownerMemberId, cursor)); return Task.FromResult(new ImportedContactPage([], null)); }
        public Task<IReadOnlyList<ExportContact>> GetExportContactsAsync(string ownerMemberId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ExportContact>>([]);
        public Task<InviteBatchDetailResponse?> GetInviteBatchAsync(string ownerMemberId, string batchId, CancellationToken ct) =>
            Task.FromResult<InviteBatchDetailResponse?>(null);
        public Task<InvitationDispatch> ResendInvitationAsync(string ownerMemberId, string invitationId, int expiresInDays, string idempotencyKey, CancellationToken ct)
        { Calls.Add(("ResendInvitation", ownerMemberId, invitationId)); return Task.FromResult(new InvitationDispatch(invitationId, "link", Token, Now)); }
        public Task<InvitationPreviewResponse> OpenInvitationAsync(string viewerMemberId, string token, CancellationToken ct)
        { Calls.Add(("OpenInvitation", viewerMemberId, token)); return Task.FromResult(new InvitationPreviewResponse(InvitationId, Owner, "Owner", null, "OPENED", Now)); }
        public Task<InvitationAcceptResponse> AcceptPendingInvitationAsync(string recipientMemberId, string invitationId, string idempotencyKey, CancellationToken ct)
        { Calls.Add(("AcceptPendingInvitation", recipientMemberId, invitationId)); return Task.FromResult(new InvitationAcceptResponse(invitationId, "request", "REQUEST_PENDING", "link")); }

        public Task<VentureResponse> CreateVentureAsync(string ownerMemberId, VentureCreateRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<VentureResponse>> ListVenturesAsync(string ownerMemberId, CancellationToken ct) => throw new NotSupportedException();
        public Task<VentureResponse?> GetVentureAsync(string ownerMemberId, string ventureId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ContactImportResponse> ImportContactsAsync(string ownerMemberId, IReadOnlyList<ProtectedContactImport> contacts, int retentionDays, CancellationToken ct) => throw new NotSupportedException();
        public Task<InviteBatchResponse> CreateInviteBatchAsync(string ownerMemberId, InviteBatchCreateRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<InvitationAcceptResponse> AcceptInvitationAsync(string recipientMemberId, string token, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciContactPage> GetSciAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct, string? band = null, string? contactMemberId = null, string? linkId = null) => throw new NotSupportedException();
        public Task<SciSummaryResponse> GetSciSummaryAsync(string ownerMemberId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SciHistoryPoint>> GetSciHistoryAsync(string ownerMemberId, DateOnly from, CancellationToken ct)
        { Calls.Add(("SciHistory", ownerMemberId, from.ToString("yyyy-MM-dd"))); return Task.FromResult<IReadOnlyList<SciHistoryPoint>>([new(from, 1, 2)]); }
        public Task<SciReachOutPage> GetReachOutAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipOutcomeResponse> CreateOutcomeAsync(string memberId, RelationshipOutcomeCreateRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipOutcomeResponse> DecideOutcomeAsync(string memberId, string outcomeId, RelationshipOutcomeDecisionRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<PendingInvitationPage> ListPendingInvitationsAsync(string memberId, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeInvitationAsync(string ownerMemberId, string invitationId, CancellationToken ct)
        { Calls.Add(("RevokeInvitation", ownerMemberId, invitationId)); return Task.CompletedTask; }
        public Task DeleteContactAsync(string ownerMemberId, string linkId, CancellationToken ct)
        { Calls.Add(("DeleteContact", ownerMemberId, linkId)); return Task.CompletedTask; }
        public Task RemoveConnectionAsync(string memberId, string connectionId, CancellationToken ct)
        { Calls.Add(("RemoveConnection", memberId, connectionId)); return Task.CompletedTask; }
        public Task<MemberDiscoveryPreferenceResponse> GetDiscoveryPreferenceAsync(string memberId, CancellationToken ct) =>
            Task.FromResult(new MemberDiscoveryPreferenceResponse(true,true,"\"0\"",Now));
        public Task<MemberDiscoveryPreferenceResponse> SaveDiscoveryPreferenceAsync(string memberId, MemberDiscoveryPreferenceRequest request, string expectedETag, CancellationToken ct) =>
            Task.FromResult(new MemberDiscoveryPreferenceResponse(request.FindByPhone,request.FindByEmail,"\"1\"",Now));
        public Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId, bool pendingOnly, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipInteractionResponse?> GetMeetingAsync(string memberId, string commitId, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId, MeetingResponseRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<InAppNotificationPage> GetInAppNotificationsAsync(string memberId,string? cursor,int limit,CancellationToken ct) =>
            Task.FromResult(new InAppNotificationPage([],null));
    }
}
