using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class DeletionReceiptTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Receipt_only_confirms_a_committed_request_with_the_matching_secret_and_key()
    {
        using var app = factory.WithMemberSessions();
        using var client = app.CreateClient();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var receipts = services.GetRequiredService<DeletionReceiptService>();
        var db = services.GetRequiredService<CoreDbContext>();
        var replay = services.GetRequiredService<EventCommandReplay>();
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var key = Guid.NewGuid().ToString("N");

        async Task<HttpStatusCode> Check(string token, string requestKey)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/auth/deletion-receipt");
            request.Headers.Authorization = new AuthenticationHeaderValue("DeletionReceipt", token);
            request.Headers.Add("Idempotency-Key", requestKey);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.NotFound, await Check(secret, key));
        Assert.Throws<DomainException>(() => receipts.Record("invalid", key));
        Task<string> Commit() => replay.ExecuteAsync("event.command.member.privacy.create", "member", key,
            "privacy:member", new { confirmed = true }, 202, () =>
            {
                receipts.Record(secret, key);
                return Task.FromResult("accepted");
            }, default);
        await Commit();
        await Commit();
        Assert.Equal(HttpStatusCode.NoContent, await Check(secret, key));
        Assert.Equal(HttpStatusCode.NotFound, await Check(secret, "different"));
        Assert.Equal(HttpStatusCode.NotFound, await Check(Convert.ToBase64String(new byte[32]), key));
        var row = db.IdempotencyRecords.Single(x => x.Scope == "privacy.deletion.receipt");
        Assert.NotEqual(secret, row.IdempotencyKey);
        Assert.Null(row.ResponseBody);
        row.CreatedAt = DateTimeOffset.UtcNow.AddDays(-2);
        row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, await Check(secret, key));
    }
}
