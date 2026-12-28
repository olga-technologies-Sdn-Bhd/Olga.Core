using System.Globalization;
using Olga.Core.Application;
using Olga.Core.Domain;

namespace Olga.Core.Api;

public sealed class PhoneVerificationRateLimitFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (DomainException ex) when (ex.StatusCode == 429 && ex.Details is PhoneRetryAfter delay)
        {
            context.HttpContext.Response.Headers.RetryAfter = delay.Seconds.ToString(CultureInfo.InvariantCulture);
            throw;
        }
    }
}
