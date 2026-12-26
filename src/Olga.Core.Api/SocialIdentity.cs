using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Api;

public sealed class SocialIdentity(IConfiguration config, IHttpClientFactory clients, TimeProvider clock)
{
    private static ConfigurationManager<OpenIdConnectConfiguration> Discovery(string issuer) =>
        new(issuer + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever());
    private readonly ConfigurationManager<OpenIdConnectConfiguration> apple = Discovery("https://appleid.apple.com");
    private readonly ConfigurationManager<OpenIdConnectConfiguration> google = Discovery("https://accounts.google.com");
    private static DomainException Invalid() => new("PROVIDER_VERIFICATION_FAILED", 403);

    public bool AppleEnabled =>
        !string.IsNullOrWhiteSpace(config["SocialAuth:AppleKeyId"]) &&
        !string.IsNullOrWhiteSpace(config["SocialAuth:AppleTeamId"]) &&
        !string.IsNullOrWhiteSpace(config["SocialAuth:ApplePrivateKey"]) &&
        !string.IsNullOrWhiteSpace(config["SocialAuth:AppleBundleId"]) &&
        !string.IsNullOrWhiteSpace(config["SocialAuth:AppleServiceId"]);

    private sealed record AppleUser(AppleName? Name);
    private sealed record AppleName(string? FirstName, string? LastName);

    // Apple posts this optional, editable suggestion separately from the verified identity.
    public static string? AppleDisplayName(string? user)
    {
        if (string.IsNullOrWhiteSpace(user) || user.Length > 4096) return null;
        try
        {
            var name = JsonSerializer.Deserialize<AppleUser>(user, JsonSerializerOptions.Web)?.Name;
            var display = $"{name?.FirstName?.Trim()} {name?.LastName?.Trim()}".Trim();
            return display.Length is > 0 and <= 150 && !display.Any(char.IsControl) ? display : null;
        }
        catch (JsonException) { return null; }
    }

    public Task<VerifiedLogin> VerifyAsync(string provider, string token, string nonce, string? code, bool web, CancellationToken ct)
        => ValidateAsync(provider, token, nonce, code, web, null, ct);

    private async Task<VerifiedLogin> ValidateAsync(string provider, string token, string? nonce, string? code,
        bool web, string? exchangingFor, CancellationToken ct)
    {
        var isApple = provider == "APPLE";
        if (isApple && !AppleEnabled) throw new DomainException("PROVIDER_NOT_CONFIGURED", 503);
        var audience = config[isApple ? (web ? "SocialAuth:AppleServiceId" : "SocialAuth:AppleBundleId") : "SocialAuth:GoogleAudience"];
        if (string.IsNullOrWhiteSpace(audience)) throw new DomainException("PROVIDER_NOT_CONFIGURED", 503);
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16000 || code?.Length > 4096) throw Invalid();
        var manager = isApple ? apple : google;
        var metadata = await manager.GetConfigurationAsync(ct);
        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuers = isApple ? ["https://appleid.apple.com"] : ["https://accounts.google.com", "accounts.google.com"],
            ValidateAudience = true, ValidAudience = audience, IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true, IssuerSigningKeys = metadata.SigningKeys,
            RequireSignedTokens = true, ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(30)
        });
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException) manager.RequestRefresh();
        if (!result.IsValid || result.ClaimsIdentity is null) throw Invalid();
        var id = result.ClaimsIdentity;
        var subject = id.FindFirst("sub")?.Value;
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255 ||
            (exchangingFor is null ? id.FindFirst("nonce")?.Value != nonce : subject != exchangingFor) ||
            !long.TryParse(id.FindFirst("iat")?.Value, out var issued) || issued < now - 300 || issued > now + 30) throw Invalid();
        var email = string.Equals(id.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase)
            ? id.FindFirst("email")?.Value : null;
        return new(provider, subject, id.FindFirst("name")?.Value, Code: isApple ? code : null, Audience: audience, ClaimedEmail: email);
    }

    // Use the fresh deletion authorization only for revocation. Never persist Apple refresh tokens.
    public async Task RevokeAppleAsync(VerifiedLogin login, CancellationToken ct)
    {
        if (login.Provider != "APPLE") return;
        var pem = config["SocialAuth:ApplePrivateKey"];
        var team = config["SocialAuth:AppleTeamId"];
        var kid = config["SocialAuth:AppleKeyId"];
        if (string.IsNullOrWhiteSpace(pem) || string.IsNullOrWhiteSpace(kid) || string.IsNullOrWhiteSpace(team))
            throw new DomainException("APPLE_REVOCATION_UNAVAILABLE", 503);
        if (string.IsNullOrWhiteSpace(login.Code) || string.IsNullOrWhiteSpace(login.Audience)) throw Invalid();
        using var signer = ECDsa.Create();
        signer.ImportFromPem(pem.Replace("\\n", "\n"));
        var secret = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = team, Audience = "https://appleid.apple.com", Expires = clock.GetUtcNow().UtcDateTime.AddMinutes(4),
            Claims = new Dictionary<string, object> { ["sub"] = login.Audience },
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(signer) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256)
        });
        using var client = clients.CreateClient("AppleRevocation");
        var form = new Dictionary<string, string> { ["client_id"] = login.Audience, ["client_secret"] = secret,
            ["code"] = login.Code, ["grant_type"] = "authorization_code" };
        if (login.Audience == config["SocialAuth:AppleServiceId"])
            form["redirect_uri"] = config["InviteLinks:BaseUrl"]!.TrimEnd('/') + "/auth/apple/callback";
        using var response = await client.PostAsync("https://appleid.apple.com/auth/token", new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode) throw new DomainException("APPLE_REVOCATION_UNAVAILABLE", 503);
        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!data.RootElement.TryGetProperty("id_token", out var identity) ||
            !data.RootElement.TryGetProperty("refresh_token", out var refreshToken) ||
            string.IsNullOrWhiteSpace(refreshToken.GetString())) throw Invalid();
        // The exchange is server-to-server. Bind the returned grant to the verified account
        // before revoking it, even if a client submits an unrelated code.
        await ValidateAsync("APPLE", identity.GetString() ?? "", null, null,
            login.Audience == config["SocialAuth:AppleServiceId"], login.Subject, ct);
        var refresh = refreshToken.GetString()!;
        using var revoked = await client.PostAsync("https://appleid.apple.com/auth/revoke", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["client_id"] = login.Audience, ["client_secret"] = secret,
                ["token"] = refresh, ["token_type_hint"] = "refresh_token" }), ct);
        if (!revoked.IsSuccessStatusCode) throw new DomainException("APPLE_REVOCATION_UNAVAILABLE", 503);
    }
}
