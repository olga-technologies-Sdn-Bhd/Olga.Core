using System.Globalization;
using System.Threading.RateLimiting;
using Olga.Core.Application;
using Olga.Core.Contracts;

namespace Olga.Core.Api;

public sealed class PhoneVerificationRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> send = Create(5);
    private readonly PartitionedRateLimiter<string> check = Create(20);

    private static PartitionedRateLimiter<string> Create(int permits) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetSlidingWindowLimiter(key,
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = permits, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 10,
                QueueLimit = 0, AutoReplenishment = true
            }));

    public ValueTask<RateLimitLease> AcquireAsync(string phoneKey, bool checking, CancellationToken ct) =>
        (checking ? check : send).AcquireAsync(phoneKey, 1, ct);

    public void Dispose() { send.Dispose(); check.Dispose(); }
}

public sealed class PhoneVerificationRateLimitFilter(PhoneVerificationRateLimiter limits, IIdentityProtector identities) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var start = context.Arguments.OfType<PhoneVerificationStartRequest>().SingleOrDefault();
        var check = context.Arguments.OfType<PhoneVerificationCheckRequest>().SingleOrDefault();
        var phone = start?.Phone ?? check?.Phone;
        if (string.IsNullOrWhiteSpace(phone)) return await next(context);
        var http = context.HttpContext;
        // Normalize formatting and keep phone numbers out of limiter keys.
        using var lease = await limits.AcquireAsync(identities.PhoneLookupHash(phone), check is not null, http.RequestAborted);
        if (lease.IsAcquired) return await next(context);
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Results.Json(new ApiError("PHONE_VERIFICATION_RATE_LIMITED", "Too many verification requests. Please try again later.", http.TraceIdentifier),
            statusCode: StatusCodes.Status429TooManyRequests, contentType: "application/problem+json");
    }
}
