using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed record AdminDirectoryOptions(Guid ManagedIdentityClientId, Guid TenantId, Guid ServicePrincipalId,
    Guid CommunityAdminRoleId, Uri? InviteRedirectUrl = null);

public sealed class EntraAdminDirectory(HttpClient client, TokenCredential credential, AdminDirectoryOptions options) : IAdminDirectory
{
    private static readonly Uri Graph = new("https://graph.microsoft.com/");
    private static readonly TokenRequestContext TokenRequest = new(["https://graph.microsoft.com/.default"]);

    public async Task<AdminDirectoryAccount> FindCommunityAdminAsync(string workEmail, CancellationToken ct)
    {
        var user = await FindUserAsync(workEmail, ct) ?? throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_NOT_FOUND", 404);
        if (!await HasCommunityAdminRoleAsync(user.Id, ct))
            throw new DomainException("ADMIN_TARGET_COMMUNITY_ROLE_REQUIRED", 409);
        return ToAccount(user.Id, user.DisplayName, workEmail);
    }

    public async Task<(AdminDirectoryAccount Account, bool InvitationPending)> EnsureCommunityAdminAsync(string workEmail, CancellationToken ct)
    {
        var redirect = options.InviteRedirectUrl ?? throw new DomainException("ADMIN_INVITE_AND_GRANT_DISABLED", 403);
        var user = await FindUserAsync(workEmail, ct);
        if (user is not null && user.AccountEnabled != true)
            throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_DISABLED", 409);

        var objectId = user?.Id ?? await InviteAsync(workEmail, redirect, ct);
        if (user is null || !await HasCommunityAdminRoleAsync(objectId, ct))
        {
            var assigned = await SendAsync<RoleAssignment>(HttpMethod.Post,
                new Uri(Graph, $"v1.0/servicePrincipals/{options.ServicePrincipalId:D}/appRoleAssignedTo"),
                new { principalId = objectId, resourceId = options.ServicePrincipalId, appRoleId = options.CommunityAdminRoleId },
                allowAssignmentConflict: true, ct);
            // Another assignment can win after the read. Only accept it if the exact direct role now exists.
            if (assigned is null && !await HasCommunityAdminRoleAsync(objectId, ct))
                throw new DomainException("ADMIN_DIRECTORY_ROLE_ASSIGNMENT_FAILED", 503);
        }

        var pending = user is null || string.Equals(user.ExternalUserState, "PendingAcceptance", StringComparison.OrdinalIgnoreCase);
        return (ToAccount(objectId, user?.DisplayName, workEmail), pending);
    }

    private async Task<Guid> InviteAsync(string email, Uri redirect, CancellationToken ct)
    {
        var invitation = await SendAsync<Invitation>(HttpMethod.Post, new Uri(Graph, "v1.0/invitations"),
            new { invitedUserEmailAddress = email, inviteRedirectUrl = redirect.AbsoluteUri, sendInvitationMessage = true },
            allowAssignmentConflict: false, ct);
        if (invitation?.InvitedUser is not { Id: var objectId } || objectId == Guid.Empty)
            throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
        return objectId;
    }

    private static AdminDirectoryAccount ToAccount(Guid id, string? name, string email)
    {
        var displayName = string.IsNullOrWhiteSpace(name) ? email : name;
        return new AdminDirectoryAccount(id, displayName[..Math.Min(displayName.Length, 200)], email);
    }

    private async Task<DirectoryUser?> FindUserAsync(string workEmail, CancellationToken ct)
    {
        var email = workEmail.Replace("'", "''");
        var filter = Uri.EscapeDataString($"userPrincipalName eq '{email}' or mail eq '{email}'");
        var users = await ReadAsync<Page<DirectoryUser>>(new Uri(Graph,
            $"v1.0/users?$select=id,displayName,mail,userPrincipalName,accountEnabled,externalUserState&$filter={filter}&$top=2"), ct);
        if (users.Value.Length == 0 && users.NextLink is null) return null;
        if (users.Value.Length != 1 || users.NextLink is not null)
            throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_AMBIGUOUS", 409);
        var user = users.Value[0];
        if (user.Id == Guid.Empty || (user.Mail?.Equals(workEmail, StringComparison.OrdinalIgnoreCase) != true
            && user.UserPrincipalName?.Equals(workEmail, StringComparison.OrdinalIgnoreCase) != true))
            throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_NOT_FOUND", 404);
        return user;
    }

    private async Task<bool> HasCommunityAdminRoleAsync(Guid objectId, CancellationToken ct)
    {
        Uri? next = new(Graph, $"v1.0/servicePrincipals/{options.ServicePrincipalId:D}/appRoleAssignedTo?$select=principalId,appRoleId");
        while (next is not null)
        {
            var assignments = await ReadAsync<Page<RoleAssignment>>(next, ct);
            if (assignments.Value.Any(x => x.PrincipalId == objectId && x.AppRoleId == options.CommunityAdminRoleId)) return true;
            next = assignments.NextLink is null ? null : new Uri(assignments.NextLink);
        }
        return false;
    }

    private async Task<T> ReadAsync<T>(Uri uri, CancellationToken ct) where T : class =>
        await SendAsync<T>(HttpMethod.Get, uri, null, allowAssignmentConflict: false, ct)
            ?? throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);

    private async Task<T?> SendAsync<T>(HttpMethod method, Uri uri, object? body, bool allowAssignmentConflict, CancellationToken ct) where T : class
    {
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != Graph.Host || !uri.IsDefaultPort)
            throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
        try
        {
            var token = await credential.GetTokenAsync(TokenRequest, ct);
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, ct);
            if (allowAssignmentConflict && (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)) return null;
            if (body is not null && response.StatusCode == HttpStatusCode.Forbidden)
                throw new DomainException("ADMIN_DIRECTORY_WRITE_FORBIDDEN", 503);
            if (!response.IsSuccessStatusCode) throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
                ?? throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
        }
        catch (Exception ex) when (ex is HttpRequestException or Azure.Identity.AuthenticationFailedException
            or System.Text.Json.JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
        }
    }

    private sealed record Page<T>(T[] Value, [property: JsonPropertyName("@odata.nextLink")] string? NextLink);
    private sealed record DirectoryUser(Guid Id, string? DisplayName, string? Mail, string? UserPrincipalName,
        bool? AccountEnabled, string? ExternalUserState);
    private sealed record Invitation(InvitedDirectoryUser? InvitedUser);
    private sealed record InvitedDirectoryUser(Guid Id);
    private sealed record RoleAssignment(Guid PrincipalId, Guid AppRoleId);
}
