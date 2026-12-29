using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class OpenApiContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    // Non-Development environment so a developer's user-secrets (real DB connection) never leak into these InMemory tests.
    public OpenApiContractTests(WebApplicationFactory<Program> factory) => this.factory = factory.WithMemberSessions();

    [Fact]
    public async Task Generated_document_uses_only_the_browser_https_origin_behind_a_proxy()
    {
        using var document = await GetDocumentAsync(forwardedProto: "https");

        var servers = document.RootElement.GetProperty("servers").EnumerateArray().ToArray();
        var server = Assert.Single(servers);
        var url = server.GetProperty("url").GetString();

        Assert.Equal("/", url);
        Assert.DoesNotContain("http://", url!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Generated_document_exposes_required_client_headers_on_the_correct_operations()
    {
        using var document = await GetDocumentAsync();

        AssertHeader(Operation(document, "/v1/me/privacy-requests", "post"), "X-Deletion-Receipt", required: false, maxLength: 44);
        AssertHeader(Operation(document, "/v1/auth/deletion-receipt", "get"), "Idempotency-Key", required: true, maxLength: 128);

        var memberRegistration = Operation(document, "/v1/members", "post");
        AssertHeader(memberRegistration, "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(memberRegistration, "X-Member-Id");

        AssertHeader(Operation(document, "/v1/invitations/{invitationId}/resend", "post"), "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(Operation(document, "/v1/me/invitations/{invitationId}/accept", "post"), "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(Operation(document, "/v1/invitations/{token}/open", "post"), "Idempotency-Key");
        AssertNoHeader(Operation(document, "/v1/sci/summary", "get"), "Idempotency-Key");
        AssertNoHeader(Operation(document, "/v1/sci/history", "get"), "Idempotency-Key");
        AssertHeader(Operation(document, "/v1/invitations/{invitationId}/revoke", "post"), "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(Operation(document, "/v1/contacts/{linkId}", "delete"), "Idempotency-Key", required: true, maxLength: 128);

        // Invite-link files and the fallback page aren't API operations.
        var paths = document.RootElement.GetProperty("paths");
        Assert.False(paths.TryGetProperty("/i", out _));
        Assert.False(paths.TryGetProperty("/.well-known/assetlinks.json", out _));
        Assert.False(paths.TryGetProperty("/.well-known/apple-app-site-association", out _));

        var memberLookup = Operation(document, "/v1/members/{memberId}", "get");
        AssertNoHeader(memberLookup, "X-Member-Id");
        AssertNoHeader(memberLookup, "Idempotency-Key");

        var consent = Operation(document, "/v1/me/consents", "post");
        AssertNoHeader(consent, "X-Member-Id");
        AssertHeader(consent, "Idempotency-Key", required: true, maxLength: 128);

        var consentPolicy = Operation(document, "/v1/consent-policies/{purposeCode}", "get");
        AssertNoHeader(consentPolicy, "X-Member-Id");

        var profileUpdate = Operation(document, "/v1/me/profile", "patch");
        AssertNoHeader(profileUpdate, "X-Member-Id");
        AssertHeader(profileUpdate, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(profileUpdate, "If-Match", required: false);

        var fieldVisibilityGet = Operation(document, "/v1/me/field-visibility", "get");
        AssertNoHeader(fieldVisibilityGet, "X-Member-Id");
        AssertNoHeader(fieldVisibilityGet, "Idempotency-Key");
        AssertNoHeader(fieldVisibilityGet, "If-Match");

        var fieldVisibilityPut = Operation(document, "/v1/me/field-visibility/{fieldCode}", "put");
        AssertNoHeader(fieldVisibilityPut, "X-Member-Id");
        AssertHeader(fieldVisibilityPut, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(fieldVisibilityPut, "If-Match", required: true);
        Assert.Equal("SetFieldVisibility", fieldVisibilityPut.GetProperty("operationId").GetString());

        var industryQuestionnaire = Operation(document, "/v1/me/profile/industry-questionnaire", "put");
        AssertNoHeader(industryQuestionnaire, "X-Member-Id");
        AssertHeader(industryQuestionnaire, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(industryQuestionnaire, "If-Match", required: false);

        var profileImageUpload = Operation(document, "/v1/me/profile-picture", "put");
        AssertHeader(profileImageUpload, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(profileImageUpload, "If-Match", required: false);
        Assert.Equal("multipart/form-data", profileImageUpload.GetProperty("requestBody").GetProperty("content").EnumerateObject().Single().Name);

        var profileImageDelete = Operation(document, "/v1/me/profile-picture", "delete");
        AssertHeader(profileImageDelete, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(profileImageDelete, "If-Match", required: false);

        var profileImageGet = Operation(document, "/v1/members/{memberId}/profile-picture", "get");
        AssertNoHeader(profileImageGet, "Idempotency-Key");

        var lookupByEmail = Operation(document, "/v1/members/lookup", "post");
        AssertHeader(lookupByEmail, "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(lookupByEmail, "X-Member-Id");
        Assert.Equal("LookupMember", lookupByEmail.GetProperty("operationId").GetString());

        var startPhoneVerification = Operation(document, "/v1/auth/phone/verifications", "post");
        AssertHeader(startPhoneVerification, "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(startPhoneVerification, "X-Member-Id");

        var checkPhoneVerification = Operation(document, "/v1/auth/phone/verification-checks", "post");
        AssertHeader(checkPhoneVerification, "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(checkPhoneVerification, "X-Member-Id");

        var lookupByPhone = Operation(document, "/v1/members/lookup/phone", "post");
        AssertHeader(lookupByPhone, "Idempotency-Key", required: true, maxLength: 128);
        AssertNoHeader(lookupByPhone, "X-Member-Id");

        var publicEvents = Operation(document, "/v1/events", "get");
        AssertNoHeader(publicEvents, "X-Member-Id");

        var adminCreateEvent = Operation(document, "/v1/admin/communities/{communityId}/events", "post");
        AssertNoHeader(adminCreateEvent, "X-Admin-Key");
        AssertNoHeader(adminCreateEvent, "X-Member-Id");

        var adminCheckIn = Operation(document, "/v1/admin/communities/{communityId}/events/{eventId}/attendees/{memberId}/check-in", "post");
        AssertHeader(adminCheckIn, "Idempotency-Key", required: true, maxLength: 128);

        var adminMatchingPolicy = Operation(document, "/v1/admin/communities/{communityId}/events/{eventId}/matching-policy", "put");
        AssertHeader(adminMatchingPolicy, "Idempotency-Key", required: true, maxLength: 128);
        AssertHeader(adminMatchingPolicy, "If-Match", required: true);
        AssertNoHeader(adminMatchingPolicy, "X-Member-Id");
    }

    [Fact]
    public async Task Invitation_inbox_preserves_legacy_array_and_accepts_opaque_cursors()
    {
        var invitation = new InvitationPreviewResponse("inv_test", "mem_owner", "Owner", null, "OPENED", DateTimeOffset.UtcNow);
        using var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISocialCapitalService>();
            services.AddSingleton<ISocialCapitalService>(new OpenInvitationServiceStub(invitation));
        })).CreateClient();
        client.AuthorizeMember();
        using var legacy = JsonDocument.Parse(await client.GetStringAsync("/v1/me/invitations"));
        Assert.Equal(JsonValueKind.Array, legacy.RootElement.ValueKind);
        using var page = JsonDocument.Parse(await client.GetStringAsync("/v1/me/invitations?limit=50"));
        Assert.Equal("a+b/c=", page.RootElement.GetProperty("next_cursor").GetString());
        using var next = JsonDocument.Parse(await client.GetStringAsync("/v1/me/invitations?limit=50&cursor=a%2Bb%2Fc%3D"));
        Assert.Equal("next", next.RootElement.GetProperty("items")[0].GetProperty("invitation_id").GetString());
    }

    [Fact]
    public async Task Invitation_open_does_not_require_an_idempotency_key_at_runtime()
    {
        var invitation = new InvitationPreviewResponse("inv_test", "mem_owner", "Owner", null, "OPENED", DateTimeOffset.UtcNow);
        using var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISocialCapitalService>();
            services.AddSingleton<ISocialCapitalService>(new OpenInvitationServiceStub(invitation));
        })).CreateClient();

        client.AuthorizeMember();
        // Opened twice with no key: both succeed with the same invitation.
        foreach (var _ in new[] { 1, 2 })
        {
            using var response = await client.PostAsync($"/v1/invitations/{new string('a', 64)}/open", null);

            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            Assert.Equal(invitation.InvitationId, body.RootElement.GetProperty("invitation_id").GetString());
        }
        // Other invitation actions still need a key.
        using var accept = await client.PostAsync($"/v1/invitations/{new string('a', 64)}/accept", null);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, accept.StatusCode);
        Assert.Contains("IDEMPOTENCY_KEY_REQUIRED", await accept.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Every_operation_has_a_unique_name_a_meaningful_tag_and_a_documented_success_response()
    {
        using var document = await GetDocumentAsync();

        var operationIds = new List<string>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        foreach (var operation in path.Value.EnumerateObject())
        {
            var label = $"{operation.Name.ToUpperInvariant()} {path.Name}";
            Assert.True(operation.Value.TryGetProperty("operationId", out var operationId), $"{label} has no operation name.");
            operationIds.Add(operationId.GetString()!);

            var tag = Assert.Single(operation.Value.GetProperty("tags").EnumerateArray()).GetString();
            Assert.NotEqual("Olga.Core.Api", tag);

            var success = operation.Value.GetProperty("responses").EnumerateObject().Where(response => response.Name.StartsWith('2')).ToArray();
            Assert.NotEmpty(success);
            foreach (var response in success.Where(response => response.Name is "200" or "201" && path.Name != "/ready"))
                Assert.True(response.Value.TryGetProperty("content", out _), $"{label} {response.Name} has no response schema.");
        }

        Assert.Equal(operationIds.Count, operationIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Primary_intent_removal_and_sci_retry_document_their_success_responses()
    {
        using var document = await GetDocumentAsync();
        var removal = Operation(document, "/v1/me/primary-intent", "delete").GetProperty("responses");
        Assert.False(removal.TryGetProperty("200", out _));
        if (removal.GetProperty("204").TryGetProperty("content", out var content))
            Assert.Empty(content.EnumerateObject());

        var retry = Operation(document, "/v1/sci/retry", "post").GetProperty("responses");
        Assert.False(retry.TryGetProperty("200", out _));
        var json = retry.GetProperty("202").GetProperty("content").GetProperty("application/json");
        Assert.True(json.TryGetProperty("schema", out _));
    }

    [Fact]
    public async Task Event_list_response_schema_exposes_venue_and_attendance_counts()
    {
        using var document = await GetDocumentAsync();

        var properties = document.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("EventResponse").GetProperty("properties");

        Assert.True(properties.TryGetProperty("venue", out _));
        Assert.True(properties.TryGetProperty("attendee_count", out _));
        Assert.True(properties.TryGetProperty("live_count", out _));
        Assert.True(properties.TryGetProperty("check_in_required", out _));
        Assert.True(properties.TryGetProperty("registration_status", out _));
    }

    [Fact]
    public async Task Member_profile_and_field_visibility_schemas_expose_intent_and_audience()
    {
        using var document = await GetDocumentAsync();
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        var intent = schemas.GetProperty("ProfileResponse").GetProperty("properties").GetProperty("intent");
        Assert.Contains("MemberIntentSummary", intent.ToString());
        var summary = schemas.GetProperty("MemberIntentSummary").GetProperty("properties");
        Assert.True(summary.TryGetProperty("text", out _));
        Assert.True(summary.TryGetProperty("updated_at", out _));

        var page = schemas.GetProperty("FieldVisibilityPage").GetProperty("properties");
        Assert.True(page.TryGetProperty("items", out _));
        Assert.True(page.TryGetProperty("e_tag", out _));
        var item = schemas.GetProperty("FieldVisibilityResponse").GetProperty("properties");
        foreach (var name in new[] { "field_code", "audience", "updated_at", "e_tag" }) Assert.True(item.TryGetProperty(name, out _), name);
        Assert.True(schemas.GetProperty("FieldVisibilityUpdateRequest").GetProperty("properties").TryGetProperty("audience", out _));
    }

    [Fact]
    public async Task Active_consent_policy_exposes_identity_hash_and_member_decision()
    {
        using var document = await GetDocumentAsync();
        var properties = document.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("ActiveConsentPolicyResponse").GetProperty("properties");

        Assert.True(properties.TryGetProperty("policy_id", out _));
        Assert.True(properties.TryGetProperty("content_hash", out _));
        Assert.True(properties.TryGetProperty("current_decision", out _));
        Assert.True(properties.TryGetProperty("decision_captured_at", out _));
    }

    [Fact]
    public async Task Event_list_includes_is_registered_only_when_a_member_is_supplied()
    {
        using var client = factory.CreateClient();

        using var anonymous = JsonDocument.Parse(await client.GetStringAsync("/v1/events"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/events");
        request.AuthorizeMember($"events-{Guid.NewGuid():N}");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var personalised = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.NotEmpty(anonymous.RootElement.EnumerateArray());
        Assert.All(anonymous.RootElement.EnumerateArray(), e => Assert.False(e.TryGetProperty("is_registered", out _)));
        Assert.All(personalised.RootElement.EnumerateArray(), e => Assert.False(e.GetProperty("is_registered").GetBoolean()));
    }

    [Fact]
    public async Task Member_lookup_does_not_create_a_profile_for_the_caller()
    {
        var callerId = $"lookup-{Guid.NewGuid():N}";
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/members/A123");
        request.AuthorizeMember(callerId);

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        Assert.False(await db.MemberProfiles.AnyAsync(profile => profile.MemberId == callerId));
    }

    [Fact]
    public async Task Member_headers_cannot_replace_a_session()
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/members/A123");
        request.Headers.Add("X-Member-Id", new string('x', 65));

        using var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        Assert.Equal("MEMBER_AUTHENTICATION_REQUIRED", body.RootElement.GetProperty("code").GetString());
    }

    private async Task<JsonDocument> GetDocumentAsync(string? forwardedProto = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/swagger/v1/swagger.json");
        if (forwardedProto is not null)
        {
            request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        }
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    private static JsonElement Operation(JsonDocument document, string path, string method) =>
        document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

    private static void AssertHeader(JsonElement operation, string name, bool required, int? maxLength = null)
    {
        var header = operation.GetProperty("parameters").EnumerateArray()
            .Single(parameter => parameter.GetProperty("in").GetString() == "header"
                && string.Equals(parameter.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase));
        var actualRequired = header.TryGetProperty("required", out var requiredProperty) && requiredProperty.GetBoolean();
        Assert.Equal(required, actualRequired);
        if (maxLength is not null)
            Assert.Equal(maxLength.Value, header.GetProperty("schema").GetProperty("maxLength").GetInt32());
    }

    private static void AssertNoHeader(JsonElement operation, string name)
    {
        if (!operation.TryGetProperty("parameters", out var parameters)) return;
        Assert.DoesNotContain(parameters.EnumerateArray(), parameter =>
            parameter.GetProperty("in").GetString() == "header"
            && string.Equals(parameter.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class OpenInvitationServiceStub(InvitationPreviewResponse response) : ISocialCapitalService
    {
        public Task<InvitationPreviewResponse> OpenInvitationAsync(string viewerMemberId, string token, CancellationToken ct) => Task.FromResult(response);
        public Task<VentureResponse> CreateVentureAsync(string ownerMemberId, VentureCreateRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<VentureResponse>> ListVenturesAsync(string ownerMemberId, CancellationToken ct) => throw new NotSupportedException();
        public Task<VentureResponse> GetVentureAsync(string ownerMemberId, string ventureId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ContactImportResponse> ImportContactsAsync(string ownerMemberId, ContactImportRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<ContactMatchListResponse> MatchContactsAsync(string memberId, ContactMatchRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<InviteBatchResponse> CreateInviteBatchAsync(string ownerMemberId, InviteBatchCreateRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<InvitationAcceptResponse> AcceptInvitationAsync(string recipientMemberId, string token, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciContactPage> GetSciAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct, string? band = null, string? contactMemberId = null, string? linkId = null) => throw new NotSupportedException();
        public Task<SciSummaryResponse> GetSciSummaryAsync(string ownerMemberId, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciHistoryResponse> GetSciHistoryAsync(string ownerMemberId, string? range, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciReachOutPage> GetReachOutAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipOutcomeResponse> CreateOutcomeAsync(string memberId, RelationshipOutcomeCreateRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipOutcomeResponse> DecideOutcomeAsync(string memberId, string outcomeId, RelationshipOutcomeDecisionRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<ImportedContactPage> ListContactsAsync(string ownerMemberId, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<InviteBatchDetailResponse> GetInviteBatchAsync(string ownerMemberId, string batchId, CancellationToken ct) => throw new NotSupportedException();
        public Task<InvitationDispatch> ResendInvitationAsync(string ownerMemberId, string invitationId, InvitationResendRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<PendingInvitationPage> ListPendingInvitationsAsync(string memberId, string? cursor, int limit, CancellationToken ct) =>
            Task.FromResult(new PendingInvitationPage(
                [new PendingInvitationResponse(cursor == "a+b/c=" ? "next" : "first", "owner", "Owner", null, null,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1))],
                cursor is null ? "a+b/c=" : null));
        public Task<InvitationAcceptResponse> AcceptPendingInvitationAsync(string recipientMemberId, string invitationId, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeInvitationAsync(string ownerMemberId, string invitationId, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteContactAsync(string ownerMemberId, string linkId, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveConnectionAsync(string memberId, string connectionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<MemberDiscoveryPreferenceResponse> GetDiscoveryPreferenceAsync(string memberId, CancellationToken ct) => throw new NotSupportedException();
        public Task<MemberDiscoveryPreferenceResponse> SaveDiscoveryPreferenceAsync(string memberId, MemberDiscoveryPreferenceRequest request, string expectedETag, CancellationToken ct) => throw new NotSupportedException();
        public Task<InAppNotificationPage> GetInAppNotificationsAsync(string memberId, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipInteractionPage> GetInteractionsAsync(string memberId, string? contactMemberId, bool pendingOnly, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipInteractionResponse> GetMeetingAsync(string memberId, string commitId, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipInteractionResponse> RespondToMeetingAsync(string memberId, string commitId, MeetingResponseRequest request, string idempotencyKey, CancellationToken ct) => throw new NotSupportedException();
    }
}
