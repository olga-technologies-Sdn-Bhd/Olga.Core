using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Olga.Core.Application;

namespace Olga.Core.Tests;

public sealed class MemberSessionTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Theory]
    [InlineData("/v1/me/profile")]
    [InlineData("/v1/ventures")]
    [InlineData("/v1/notifications")]
    public async Task Member_headers_do_not_authenticate(string path)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Member-Id", "A123");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostgreSql_only_features_report_unavailable_without_a_database()
    {
        using var app = factory.WithMemberSessions();
        using var client = app.CreateClient();
        client.AuthorizeMember();

        using var response = await client.GetAsync("/v1/ventures");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("DATABASE_UNAVAILABLE", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Verified_session_controls_identity_and_logout_revokes_it()
    {
        using var app = factory.WithMemberSessions();
        using var client = app.CreateClient();
        client.AuthorizeMember();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/me/profile");
        request.Headers.Add("X-Member-Id", "another-user");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("A123", body.RootElement.GetProperty("member_id").GetString());
        using var logout = new HttpRequestMessage(HttpMethod.Delete, "/v1/auth/session");
        logout.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var revoked = await client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        using var denied = await client.GetAsync("/v1/me/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task Issuance_stores_only_a_hash_and_expired_sessions_are_rejected()
    {
        var repository = new TestMemberSessions();
        var service = new MemberSessionService(repository, TimeProvider.System, new MemberSessionOptions());
        var issued = await service.IssueAsync("member", "PHONE", default);
        Assert.NotEqual(issued.Token, repository.LastHash);
        Assert.Equal(64, repository.LastHash?.Length);
        Assert.Equal("member", (await service.ValidateAsync(issued.Token, default))?.MemberId);
        repository.ExpireIssued();
        Assert.Null(await service.ValidateAsync(issued.Token, default));
        Assert.Null(await service.ValidateAsync("not-a-session", default));
    }
}

internal static class MemberTestAuthentication
{
    public static WebApplicationFactory<Program> WithMemberSessions(this WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing").ConfigureServices(services => services.AddSingleton<IMemberSessionRepository>(new TestMemberSessions())));
    public static void AuthorizeMember(this HttpClient client, string memberId = "A123") => client.DefaultRequestHeaders.Authorization = Header(memberId);
    public static void AuthorizeMember(this HttpRequestMessage request, string memberId = "A123") => request.Headers.Authorization = Header(memberId);
    private static AuthenticationHeaderValue Header(string memberId) => new("Bearer", TestMemberSessions.Add(memberId));
}

internal sealed class TestMemberSessions : IMemberSessionRepository
{
    private sealed record Session(string Id, string MemberId, DateTimeOffset ExpiresAt);
    private static readonly ConcurrentDictionary<string, Session> Sessions = new();
    public string? LastHash { get; private set; }
    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    public static string Add(string memberId)
    {
        var token = "olg_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Sessions[Hash(token)] = new(Guid.NewGuid().ToString(), memberId, DateTimeOffset.UtcNow.AddHours(1));
        return token;
    }
    public Task CreateAsync(string sessionId, string memberId, string provider, string tokenHash, DateTimeOffset expiresAt, CancellationToken ct)
    { LastHash = tokenHash; Sessions[tokenHash] = new(sessionId, memberId, expiresAt); return Task.CompletedTask; }
    public Task<MemberSessionIdentity?> FindAsync(string tokenHash, CancellationToken ct) => Task.FromResult(
        Sessions.TryGetValue(tokenHash, out var row) && row.ExpiresAt > DateTimeOffset.UtcNow ? new MemberSessionIdentity(row.Id, row.MemberId) : null);
    public Task RevokeAsync(string memberId, string sessionId, CancellationToken ct)
    {
        foreach (var (hash, row) in Sessions) if (row.MemberId == memberId && row.Id == sessionId) Sessions.TryRemove(hash, out _);
        return Task.CompletedTask;
    }
    public void ExpireIssued() { if (LastHash is not null && Sessions.TryGetValue(LastHash, out var row)) Sessions[LastHash] = row with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }; }
}
