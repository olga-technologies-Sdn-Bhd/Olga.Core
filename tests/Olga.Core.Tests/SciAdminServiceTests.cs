using System.Text.Json;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;

namespace Olga.Core.Tests;

public sealed class SciAdminServiceTests
{
    private static readonly SciAdminActor Support = new("support_1", new HashSet<string> { "Olga.PlatformAdmin", "Olga.Support" });

    [Theory]
    [InlineData("VERIFIED")]
    [InlineData("WITHDRAWN")]
    public async Task CreatesOutcomeCorrectionWithTextFields(string status)
    {
        var repository = new RecordingRepository();
        var payload = JsonSerializer.SerializeToElement(new { corrected_status = status, reason = "Support verified the correction." });

        var result = await new SciAdminService(repository).CreateApprovalAsync(
            Support, new("OUTCOME_CORRECTION", "RELATIONSHIP_OUTCOME", "outcome_1", payload), default);

        Assert.Equal(1, repository.CreateCount);
        Assert.Equal("outcome_1", result.ResourceId);
        Assert.Equal(status, result.Payload.GetProperty("corrected_status").GetString());
        Assert.Equal("Support verified the correction.", result.Payload.GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("""{"corrected_status":"PENDING","reason":"Invalid status"}""")]
    [InlineData("""{"corrected_status":"VERIFIED","reason":"   "}""")]
    [InlineData("""{"corrected_status":"VERIFIED","reason":100}""")]
    [InlineData("""{"corrected_status":"VERIFIED"}""")]
    [InlineData("""{"corrected_status":"VERIFIED","reason":"A","reason":"B"}""")]
    [InlineData("""{"corrected_status":"VERIFIED","reason":"A","unexpected":1}""")]
    public async Task RejectsInvalidOutcomeCorrectionsBeforePersistence(string json)
    {
        var repository = new RecordingRepository();
        using var payload = JsonDocument.Parse(json);
        var error = await Assert.ThrowsAsync<DomainException>(() => new SciAdminService(repository).CreateApprovalAsync(
            Support, new("OUTCOME_CORRECTION", "RELATIONSHIP_OUTCOME", "outcome_1", payload.RootElement), default));

        Assert.Equal("SCI_CHANGE_PAYLOAD_INVALID", error.Code);
        Assert.Equal(0, repository.CreateCount);
    }

    [Fact]
    public async Task ScoringConfigurationFieldsStillRequireNumbers()
    {
        var repository = new RecordingRepository();
        var actor = new SciAdminActor("ops_1", new HashSet<string> { "Olga.PlatformAdmin", "Olga.ProductOperations" });
        var payload = JsonSerializer.SerializeToElement(new { reach_out_default_threshold = "70" });

        var error = await Assert.ThrowsAsync<DomainException>(() => new SciAdminService(repository).CreateApprovalAsync(
            actor, new("OPERATIONAL_SETTING", "SCI_PRODUCT_CONFIG", "SCI_PRODUCT_V1", payload), default));

        Assert.Equal("SCI_CHANGE_PAYLOAD_INVALID", error.Code);
        Assert.Equal(0, repository.CreateCount);
    }

    private sealed class RecordingRepository : ISciAdminRepository
    {
        public int CreateCount { get; private set; }

        public Task<SciAdminChangeApprovalResponse> CreateApprovalAsync(string approvalId, SciAdminActor actor,
            SciAdminChangeProposalRequest request, string payloadHash, bool autoApproved, CancellationToken ct)
        {
            CreateCount++;
            return Task.FromResult(new SciAdminChangeApprovalResponse(
                approvalId, request.ChangeType, request.ResourceType, request.ResourceId, request.Payload,
                payloadHash, actor.ActorId, DateTimeOffset.UnixEpoch, null, null, autoApproved ? "APPROVED" : "PENDING", null, [], "\"1\""));
        }

        public Task<SciAdminOverviewResponse> GetOverviewAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<SciAdminConfigurationResponse> GetConfigurationAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<SciAdminChangeApprovalPage> ListApprovalsAsync(string? status, string? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciAdminChangeApprovalResponse?> GetApprovalAsync(string approvalId, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciAdminChangeApprovalResponse> DecideApprovalAsync(string approvalId, SciAdminActor actor, bool approve, string expectedETag, CancellationToken ct) => throw new NotSupportedException();
        public Task<SciAdminChangeApprovalResponse> ApplyApprovalAsync(string approvalId, SciAdminActor actor, string expectedETag, CancellationToken ct) => throw new NotSupportedException();
    }
}
