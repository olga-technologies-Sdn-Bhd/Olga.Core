using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class PhoneVerificationRateLimiterTests
{
    private static readonly string Phone = new('a', 64);
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public async Task Cooldown_and_window_are_shared_between_contexts_and_expire_at_the_boundary()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        async Task<TimeSpan> Send(int seconds)
        {
            await using var db = new CoreDbContext(options);
            return await ((ICoreStore)db).ReservePhoneAttemptAsync(Phone, PhoneAttemptLimit.Send, Now.AddSeconds(seconds), default);
        }

        Assert.Equal(TimeSpan.Zero, await Send(0));
        Assert.Equal(TimeSpan.FromSeconds(60), await Send(0));
        Assert.Equal(TimeSpan.FromSeconds(1), await Send(59));
        for (var i = 1; i < 5; i++) Assert.Equal(TimeSpan.Zero, await Send(i * 60));
        Assert.Equal(TimeSpan.FromSeconds(300), await Send(300));
        Assert.Equal(TimeSpan.Zero, await Send(600));
        await using var inspect = new CoreDbContext(options);
        Assert.Equal(5, await inspect.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task Check_attempts_are_independent_of_sends_and_other_numbers()
    {
        await using var db = new CoreDbContext(new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        ICoreStore store = db;
        for (var i = 0; i < 10; i++)
            Assert.Equal(TimeSpan.Zero, await store.ReservePhoneAttemptAsync(Phone, PhoneAttemptLimit.Check, Now, default));

        Assert.Equal(TimeSpan.FromMinutes(10), await store.ReservePhoneAttemptAsync(Phone, PhoneAttemptLimit.Check, Now, default));
        Assert.Equal(TimeSpan.Zero, await store.ReservePhoneAttemptAsync(Phone, PhoneAttemptLimit.Send, Now, default));
        Assert.Equal(TimeSpan.Zero, await store.ReservePhoneAttemptAsync(new string('b', 64), PhoneAttemptLimit.Check, Now, default));
    }
}
