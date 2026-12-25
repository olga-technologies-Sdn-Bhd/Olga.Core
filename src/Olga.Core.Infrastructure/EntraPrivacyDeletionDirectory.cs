using System.Net;
using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Olga.Core.Application;

namespace Olga.Core.Infrastructure;

public sealed class EntraPrivacyDeletionDirectory(HttpClient client, NpgsqlDataSource source,
    IConfiguration configuration) : IPrivacyDeletionDirectory
{
    public async Task DeleteAsync(string memberId, CancellationToken ct)
    {
        var accounts = new HashSet<(Guid Tenant, Guid Object)>();
        var identities = 0;
        await using (var command = source.CreateCommand("""
            SELECT i.provider, e.tenant_id, e.object_id FROM iam.member_identity i
            LEFT JOIN iam.member_entra_account e ON e.member_id = i.member_id AND e.email_hash = i.provider_subject_hash
            WHERE i.member_id = @member
            UNION ALL
            SELECT 'EMAIL', tenant_id, object_id FROM iam.member_entra_account WHERE member_id = @member
            """))
        {
            command.Parameters.AddWithValue("member", memberId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                identities++;
                var provider = reader.GetString(0);
                if (provider is "PHONE" or "APPLE" or "GOOGLE") continue; // Direct providers have no Entra account.
                if (provider != "EMAIL") throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_MAPPING_REQUIRED");
                if (reader.IsDBNull(1) || reader.IsDBNull(2))
                    throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_MAPPING_REQUIRED");
                accounts.Add((reader.GetGuid(1), reader.GetGuid(2)));
            }
        }
        // Legacy IAM cleanup may already have removed the only ownership evidence.
        if (identities == 0) throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_MAPPING_REQUIRED");
        if (accounts.Count == 0) return;
        var secret = configuration["PrivacyDeletion:Entra:ClientSecret"];
        if (!Guid.TryParse(configuration["PrivacyDeletion:Entra:TenantId"], out var tenant) || tenant == Guid.Empty ||
            !Guid.TryParse(configuration["PrivacyDeletion:Entra:ClientId"], out var app) || app == Guid.Empty ||
            string.IsNullOrWhiteSpace(secret))
            throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_CONFIGURATION_REQUIRED");
        if (accounts.Any(x => x.Tenant != tenant || x.Object == Guid.Empty))
            throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_TENANT_MISMATCH");
        var credential = new ClientSecretCredential(tenant.ToString("D"), app.ToString("D"),
            secret);
        AccessToken token;
        try { token = await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), ct); }
        catch (AuthenticationFailedException) { throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_AUTHENTICATION_FAILED"); }
        foreach (var account in accounts)
            await new EntraUserDeletionClient(client).DeleteAsync(account.Object, token.Token, ct);
    }
}

// Standard Entra deletion; Microsoft manages its separate recovery retention.
public sealed class EntraUserDeletionClient(HttpClient client)
{
    public async Task DeleteAsync(Guid objectId, string token, CancellationToken ct)
    {
        if (objectId == Guid.Empty) throw new PrivacyDeletionRetryException("PRIVACY_ENTRA_MAPPING_REQUIRED");
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"https://graph.microsoft.com/v1.0/users/{objectId:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return;
        var code = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "PRIVACY_ENTRA_PERMISSION_DENIED",
            HttpStatusCode.TooManyRequests => "PRIVACY_ENTRA_THROTTLED",
            _ => "PRIVACY_ENTRA_DELETE_FAILED"
        };
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(5);
        throw new PrivacyDeletionRetryException(code, TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 300, 86400)));
    }
}
