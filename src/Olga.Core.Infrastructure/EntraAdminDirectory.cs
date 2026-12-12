using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Infrastructure;

public sealed record AdminDirectoryOptions(Guid ManagedIdentityClientId, Guid TenantId, Guid ServicePrincipalId, Guid CommunityAdminRoleId);

public sealed class EntraAdminDirectory(HttpClient client, TokenCredential credential, AdminDirectoryOptions options) : IAdminDirectory
{
    private static readonly Uri Graph = new("https://graph.microsoft.com/");
    private static readonly TokenRequestContext TokenRequest = new(["https://graph.microsoft.com/.default"]);

    public async Task<AdminDirectoryAccount> FindCommunityAdminAsync(string workEmail, CancellationToken ct)
    {
        var email = workEmail.Replace("'", "''");
        var filter = Uri.EscapeDataString($"userPrincipalName eq '{email}' or mail eq '{email}'");
        var users = await ReadAsync<Page<DirectoryUser>>(new Uri(Graph,
            $"v1.0/users?$select=id,displayName,mail,userPrincipalName&$filter={filter}&$top=2"), ct);
        if (users.Value.Length == 0) throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_NOT_FOUND", 404);
        if (users.Value.Length != 1 || users.NextLink is not null)
            throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_AMBIGUOUS", 409);
        var user = users.Value[0];
        if (user.Id == Guid.Empty || (user.Mail?.Equals(workEmail, StringComparison.OrdinalIgnoreCase) != true
            && user.UserPrincipalName?.Equals(workEmail, StringComparison.OrdinalIgnoreCase) != true))
            throw new DomainException("ADMIN_DIRECTORY_ACCOUNT_NOT_FOUND", 404);

        // Only direct CommunityAdmin assignments are eligible for this provisioning workflow.
        Uri? next = new(Graph, $"v1.0/servicePrincipals/{options.ServicePrincipalId:D}/appRoleAssignedTo?$select=principalId,appRoleId");
        while (next is not null)
        {
            var assignments = await ReadAsync<Page<RoleAssignment>>(next, ct);
            if (assignments.Value.Any(x => x.PrincipalId == user.Id && x.AppRoleId == options.CommunityAdminRoleId))
            {
                var displayName = string.IsNullOrWhiteSpace(user.DisplayName) ? workEmail : user.DisplayName;
                return new AdminDirectoryAccount(user.Id, displayName[..Math.Min(displayName.Length, 200)], workEmail);
            }
            next = assignments.NextLink is null ? null : new Uri(assignments.NextLink);
        }
        throw new DomainException("ADMIN_TARGET_COMMUNITY_ROLE_REQUIRED", 409);
    }

    private async Task<T> ReadAsync<T>(Uri uri, CancellationToken ct) where T : class
    {
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != Graph.Host || !uri.IsDefaultPort)
            throw new DomainException("ADMIN_DIRECTORY_UNAVAILABLE", 503);
        try
        {
            var token = await credential.GetTokenAsync(TokenRequest, ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await client.SendAsync(request, ct);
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
    private sealed record DirectoryUser(Guid Id, string? DisplayName, string? Mail, string? UserPrincipalName);
    private sealed record RoleAssignment(Guid PrincipalId, Guid AppRoleId);
}
