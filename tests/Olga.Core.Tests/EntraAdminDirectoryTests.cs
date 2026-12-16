using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class EntraAdminDirectoryTests
{
    private const string Email = "jigar@example.test";
    private static readonly Guid UserId = Guid.Parse("7858fc02-5920-4650-b03d-596ddca72735");
    private static readonly AdminDirectoryOptions Options = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        new Uri("https://admin.example.test/"));

    [Fact]
    public async Task New_guest_is_invited_and_assigned_the_configured_role()
    {
        using var handler = new GraphHandler();
        using var client = new HttpClient(handler);
        var directory = new EntraAdminDirectory(client, new FixedToken(), Options);

        var (account, pending) = await directory.EnsureCommunityAdminAsync(Email, default);

        Assert.Equal(UserId, account.ObjectId);
        Assert.True(pending);
        Assert.Equal(1, handler.Invitations);
        Assert.Equal(1, handler.Assignments);
    }

    [Fact]
    public async Task Retry_after_invitation_reuses_the_guest_and_assigns_only_the_missing_role()
    {
        using var handler = new GraphHandler { GuestExists = true };
        using var client = new HttpClient(handler);
        var directory = new EntraAdminDirectory(client, new FixedToken(), Options);

        await directory.EnsureCommunityAdminAsync(Email, default);
        var (account, pending) = await directory.EnsureCommunityAdminAsync(Email, default);

        Assert.Equal(UserId, account.ObjectId);
        Assert.True(pending);
        Assert.Equal(0, handler.Invitations);
        Assert.Equal(1, handler.Assignments);
    }

    private sealed class GraphHandler : HttpMessageHandler
    {
        public bool GuestExists { get; init; }
        public int Invitations { get; private set; }
        public int Assignments { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var rolePath = $"/v1.0/servicePrincipals/{Options.ServicePrincipalId:D}/appRoleAssignedTo";
            var assignment = new { principalId = UserId, appRoleId = Options.CommunityAdminRoleId };
            if (request.Method == HttpMethod.Get && path == "/v1.0/users")
            {
                var guest = new { id = UserId, mail = Email, accountEnabled = true, externalUserState = "PendingAcceptance" };
                return Json(new { value = GuestExists ? new[] { guest } : [] });
            }
            if (request.Method == HttpMethod.Get && path == rolePath)
                return Json(new { value = Assignments > 0 ? new[] { assignment } : [] });

            Assert.Equal(HttpMethod.Post, request.Method);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
            if (path == "/v1.0/invitations")
            {
                Assert.Equal(Email, body.GetProperty("invitedUserEmailAddress").GetString());
                Assert.Equal(Options.InviteRedirectUrl!.AbsoluteUri, body.GetProperty("inviteRedirectUrl").GetString());
                Assert.True(body.GetProperty("sendInvitationMessage").GetBoolean());
                Invitations++;
                return Json(new { invitedUser = new { id = UserId } }, HttpStatusCode.Created);
            }

            Assert.Equal(rolePath, path);
            Assert.Equal(UserId, body.GetProperty("principalId").GetGuid());
            Assert.Equal(Options.ServicePrincipalId, body.GetProperty("resourceId").GetGuid());
            Assert.Equal(Options.CommunityAdminRoleId, body.GetProperty("appRoleId").GetGuid());
            Assignments++;
            return Json(assignment, HttpStatusCode.Created);
        }

        private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(body) };
    }

    private sealed class FixedToken : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
