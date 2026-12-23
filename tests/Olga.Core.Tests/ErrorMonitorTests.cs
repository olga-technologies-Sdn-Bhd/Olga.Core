using System.Security.Claims;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Tests;

public sealed class ErrorMonitorTests
{
    private static ClaimsPrincipal User(string role) =>
        new(new ClaimsIdentity([new Claim("roles", role)], "Test"));

    private sealed class Logs : IErrorMonitorRepository
    {
        public int Calls { get; private set; }
        public Task<ErrorSnapshot> QueryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ErrorSnapshot("dev", from, to, [], new Dictionary<string, DateTimeOffset>()));
        }
    }

    [Theory]
    [InlineData("Olga.CommunityAdmin")]
    [InlineData("Olga.Support")]
    [InlineData("Olga.EventStaff")]
    public async Task Other_roles_cannot_query_the_workspace(string role)
    {
        var logs = new Logs();
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new ErrorMonitorService(logs).ReadAsync(User(role), null, null, null, default));
        Assert.Equal(403, error.StatusCode);
        Assert.Equal(0, logs.Calls);
    }

    [Fact]
    public async Task Platform_admin_defaults_to_thirty_minutes()
    {
        var snapshot = await new ErrorMonitorService(new Logs()).ReadAsync(
            User("Olga.PlatformAdmin"), null, null, null, default);
        Assert.Equal(TimeSpan.FromMinutes(30), snapshot.To - snapshot.From);
    }

    [Fact]
    public async Task Rejects_unbounded_or_ambiguous_ranges_before_querying()
    {
        var logs = new Logs();
        var service = new ErrorMonitorService(logs);
        var user = User("Olga.PlatformAdmin");
        var end = DateTimeOffset.UtcNow.AddHours(-1);
        await Assert.ThrowsAsync<DomainException>(() => service.ReadAsync(user, 10081, null, null, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ReadAsync(user, null, end.AddDays(-8), end, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ReadAsync(user, 30, end.AddHours(-1), end, default));
        await Assert.ThrowsAsync<DomainException>(() => service.ReadAsync(user, null, end, null, default));
        Assert.Equal(0, logs.Calls);
    }
}
