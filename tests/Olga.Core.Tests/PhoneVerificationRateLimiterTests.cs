using Olga.Core.Api;

namespace Olga.Core.Tests;

public sealed class PhoneVerificationRateLimiterTests
{
    [Fact]
    public async Task One_phone_cannot_consume_another_phones_allowance_or_its_code_check_allowance()
    {
        using var limits = new PhoneVerificationRateLimiter();
        for (var i = 0; i < 5; i++)
        {
            using var allowed = await limits.AcquireAsync("phone-a", false, default);
            Assert.True(allowed.IsAcquired);
        }
        using var rejected = await limits.AcquireAsync("phone-a", false, default);
        using var otherPhone = await limits.AcquireAsync("phone-b", false, default);
        using var codeCheck = await limits.AcquireAsync("phone-a", true, default);
        Assert.False(rejected.IsAcquired);
        Assert.True(otherPhone.IsAcquired);
        Assert.True(codeCheck.IsAcquired);
    }
}
