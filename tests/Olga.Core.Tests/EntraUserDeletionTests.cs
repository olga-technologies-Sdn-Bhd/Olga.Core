using System.Net;
using System.Net.Http.Headers;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class EntraUserDeletionTests
{
    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Deletes_only_the_bound_object_and_accepts_already_absent(HttpStatusCode status)
    {
        var id = Guid.NewGuid();
        using var handler = new ResponseHandler(status, request =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal($"https://graph.microsoft.com/v1.0/users/{id:D}", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization!.Parameter);
        });
        using var client = new HttpClient(handler);
        await new EntraUserDeletionClient(client).DeleteAsync(id, "test-token", default);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "PRIVACY_ENTRA_PERMISSION_DENIED", 300)]
    [InlineData(HttpStatusCode.TooManyRequests, "PRIVACY_ENTRA_THROTTLED", 900)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "PRIVACY_ENTRA_DELETE_FAILED", 300)]
    public async Task Failures_preserve_controlled_codes_and_retry_after(HttpStatusCode status, string code, int seconds)
    {
        using var handler = new ResponseHandler(status, retrySeconds: seconds);
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<PrivacyDeletionRetryException>(() =>
            new EntraUserDeletionClient(client).DeleteAsync(Guid.NewGuid(), "test-token", default));
        Assert.Equal(code, error.Code);
        Assert.Equal(TimeSpan.FromSeconds(seconds), error.RetryAfter);
    }

    [Fact]
    public void Old_local_identity_evidence_cannot_complete_external_account_deletion()
    {
        var tasks = PrivacyDeletionEvidence.Domains.Select(domain => new PrivacyRequestTask
        {
            DomainCode = domain, ActionType = "DELETE", Status = "COMPLETED",
            EvidenceCode = "CORE_DELETE_V2", CompletedAt = DateTimeOffset.UtcNow
        }).ToArray();
        Assert.False(PrivacyDeletionEvidence.IsComplete(tasks));
        tasks.Single(x => x.DomainCode == "IAM").EvidenceCode = "CORE_DELETE_V3";
        Assert.True(PrivacyDeletionEvidence.IsComplete(tasks));
    }

    private sealed class ResponseHandler(HttpStatusCode status, Action<HttpRequestMessage>? inspect = null,
        int retrySeconds = 300) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            inspect?.Invoke(request);
            var response = new HttpResponseMessage(status);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retrySeconds));
            return Task.FromResult(response);
        }
    }
}
