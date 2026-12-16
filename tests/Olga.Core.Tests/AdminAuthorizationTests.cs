using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class AdminAuthorizationTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Admin_routes_require_authentication_but_mobile_events_remain_anonymous()
    {
        using var client = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing")).CreateClient();

        using var admin = await client.GetAsync("/v1/admin/context");
        using var mobile = await client.GetAsync("/v1/events");

        Assert.Equal(HttpStatusCode.Unauthorized, admin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mobile.StatusCode);
    }

    [Fact]
    public async Task Existing_mobile_routes_keep_member_header_and_response_contracts()
    {
        using var client = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing")).CreateClient();
        using var events = await client.GetAsync("/v1/events");
        using var profileRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/me/profile");
        profileRequest.Headers.Add("X-Member-Id", "A123");
        using var profile = await client.SendAsync(profileRequest);

        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        using var eventsJson = JsonDocument.Parse(await events.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, eventsJson.RootElement.ValueKind);
        using var profileJson = JsonDocument.Parse(await profile.Content.ReadAsStringAsync());
        Assert.True(profileJson.RootElement.TryGetProperty("member_id", out _));
        Assert.True(profileJson.RootElement.TryGetProperty("display_name", out _));
        Assert.False(profileJson.RootElement.TryGetProperty("community_id", out _));
    }

    [Fact]
    public async Task Venue_photo_rejects_member_header_when_development_mode_is_disabled()
    {
        using var client = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing")).CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/venues/venue-a/image");
        request.Headers.Add("X-Member-Id", "A123");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
    }

    [Fact]
    public async Task Authenticated_identity_without_admin_role_is_forbidden()
    {
        using var client = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services => services
                .AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthenticationHandler.TestSchemeName;
                    options.DefaultChallengeScheme = TestAuthenticationHandler.TestSchemeName;
                    options.DefaultForbidScheme = TestAuthenticationHandler.TestSchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.TestSchemeName, _ => { }));
        }).CreateClient();

        using var response = await client.GetAsync("/v1/admin/context");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cross_community_denial_is_not_disclosed_and_is_audited()
    {
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services => services
                .AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthenticationHandler.TestSchemeName;
                    options.DefaultChallengeScheme = TestAuthenticationHandler.TestSchemeName;
                    options.DefaultForbidScheme = TestAuthenticationHandler.TestSchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.TestSchemeName, _ => { }));
        });
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            db.Communities.AddRange(
                new Community { CommunityId = "olga", Name = "OLGA" },
                new Community { CommunityId = "other", Name = "Other" });
            db.AdminPrincipals.Add(new AdminPrincipal
            {
                AdminPrincipalId = "adm_test",
                ProviderTenantId = "test-tenant",
                ProviderSubjectHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test-user"))).ToLowerInvariant(),
                DisplayName = "Test admin"
            });
            db.AdminCommunityAccessRows.Add(new AdminCommunityAccess { AdminPrincipalId = "adm_test", CommunityId = "other", RoleCode = "Olga.CommunityAdmin", GrantedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        using var client = app.CreateClient();
        string[] paths =
        [
            "/v1/admin/communities/olga/stats",
            "/v1/admin/events/test-event/check-in-qr",
            "/v1/admin/events/test-event/report",
            "/v1/admin/events/test-event/report.csv",
            "/v1/admin/events/test-event/live-sessions"
        ];
        foreach (var path in paths)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Test-Admin-Role", "Olga.CommunityAdmin");

            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("COMMUNITY_NOT_FOUND", body.RootElement.GetProperty("code").GetString());
            var correlationId = body.RootElement.GetProperty("correlation_id").GetString();
            using var verifyScope = app.Services.CreateScope();
            var audit = Assert.Single(verifyScope.ServiceProvider.GetRequiredService<CoreDbContext>().AuditEvents,
                value => value.Action == "ADMIN_OPERATION_DENIED" && value.CorrelationId == correlationId);
            Assert.Equal("DENIED", audit.Outcome);
        }
    }
}

internal sealed class TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string TestSchemeName = "AdminAuthorizationTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var claims = new List<Claim> { new("scp", "access_as_user"), new("oid", "test-user"), new("tid", "test-tenant") };
        if (Request.Headers.TryGetValue("X-Test-Admin-Role", out var role)) claims.Add(new Claim("roles", role.ToString()));
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
