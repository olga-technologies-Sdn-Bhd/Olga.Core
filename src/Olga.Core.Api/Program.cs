using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Azure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Olga.Core.Api;
using Olga.Core.Application;
using Olga.Core.Contracts;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o => { o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower; o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull; });
const string idempotencyKeyHeader = "Idempotency-Key";
const string ifMatchHeader = "If-Match";
const string adminCorsPolicy = "AdminPortal";
const string phoneSendRateLimit = "PhoneVerificationSend";
const string phoneCheckRateLimit = "PhoneVerificationCheck";
const string contactMatchRateLimit = "ContactMatch";
var defaultCommunityId = builder.Configuration["Mvp:DefaultCommunityId"] ?? "olga";
var includeExceptionDetails = builder.Configuration.GetValue<bool>("Diagnostics:IncludeExceptionDetails");
var adminIssuer = builder.Configuration["AdminAuthentication:Issuer"] ?? "";
var adminAudience = builder.Configuration["AdminAuthentication:Audience"] ?? "";
var adminScope = builder.Configuration["AdminAuthentication:RequiredScope"] ?? "";
var adminRoles = (builder.Configuration["AdminAuthentication:AllowedRoles"] ?? "Olga.PlatformAdmin,Olga.CommunityAdmin")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var provisioningEnabled = builder.Configuration.GetValue<bool>("AdminProvisioning:Enabled");
var inviteAndGrantEnabled = provisioningEnabled
    && (builder.Environment.IsDevelopment() || builder.Environment.IsProduction())
    && builder.Configuration.GetValue<bool>("AdminProvisioning:InviteAndGrantEnabled");
var provisioningOptions = provisioningEnabled ? new AdminDirectoryOptions(
    ProvisioningId(builder.Configuration, "ManagedIdentityClientId"),
    ProvisioningId(builder.Configuration, "TenantId"), ProvisioningId(builder.Configuration, "ServicePrincipalId"),
    ProvisioningId(builder.Configuration, "CommunityAdminRoleId"),
    inviteAndGrantEnabled ? ProvisioningInviteRedirect(builder.Configuration) : null) : null;
var adminOrigins = builder.Configuration
    .GetSection("Cors:AdminOrigins")
    .GetChildren()
    .Select(section => section.Value)
    .Where(value => !string.IsNullOrWhiteSpace(value))
    .Cast<string>()
    .ToArray();
builder.Services.AddCors(options =>
{
    options.AddPolicy(adminCorsPolicy, policy => policy
        .WithOrigins(adminOrigins)
        .AllowAnyMethod()
        .AllowAnyHeader()
        .WithExposedHeaders("ETag", "X-Correlation-Id"));
});
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.RequireHttpsMetadata = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = adminIssuer,
        ValidateAudience = true,
        ValidAudience = adminAudience,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        RoleClaimType = "roles",
        NameClaimType = "name",
        ClockSkew = TimeSpan.FromMinutes(2)
    };
    if (Uri.TryCreate(adminIssuer, UriKind.Absolute, out _))
        options.MetadataAddress = $"{adminIssuer.TrimEnd('/')}/.well-known/openid-configuration";
    else
        options.Configuration = new OpenIdConnectConfiguration();
});
var memberEmailIssuer = builder.Configuration["AzureAd:Issuer"] ?? "";
var memberEmailAudience = builder.Configuration["MemberIdentity:MobileClientId"] ?? "";
builder.Services.AddAuthentication().AddJwtBearer("MemberEmailProof", options =>
{
    options.MapInboundClaims = false;
    options.RequireHttpsMetadata = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = memberEmailIssuer,
        ValidateAudience = true, ValidAudience = memberEmailAudience,
        ValidateLifetime = true, ValidateIssuerSigningKey = true,
        ClockSkew = TimeSpan.FromMinutes(2)
    };
    if (Uri.TryCreate(memberEmailIssuer, UriKind.Absolute, out _))
        options.MetadataAddress = $"{memberEmailIssuer.TrimEnd('/')}/.well-known/openid-configuration";
    else options.Configuration = new OpenIdConnectConfiguration();
});
builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, MemberSessionHandler>(MemberSessionHandler.SchemeName, _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("MemberAccess", policy => policy.AddAuthenticationSchemes(MemberSessionHandler.SchemeName).RequireAuthenticatedUser());
    options.AddPolicy("AdminAccess", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        HasScope(context.User, adminScope) && context.User.FindAll("roles").Any(claim => adminRoles.Contains(claim.Value, StringComparer.Ordinal))));
    options.AddPolicy("AdminProvisioner", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        provisioningOptions is not null && context.User.FindFirst("tid")?.Value == provisioningOptions.TenantId.ToString("D")
        && (context.User.IsInRole("Olga.PlatformAdmin") || context.User.IsInRole(AdminProvisioningService.Role))));
    options.AddPolicy("PlatformAdmin", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        HasScope(context.User, adminScope) && context.User.FindAll("roles").Any(claim => claim.Value == "Olga.PlatformAdmin")));
    options.AddPolicy("EventStaff", policy => policy.RequireAuthenticatedUser().RequireAssertion(context =>
        HasScope(context.User, adminScope) && context.User.FindAll("roles").Any(claim => claim.Value == AdminContextService.EventStaffRole)));
});
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        // Resolve API calls against the origin that served Swagger, never Kestrel's internal HTTP endpoint.
        document.Servers = [new OpenApiServer { Url = "/" }];
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["MemberSession"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "opaque" };
        document.Components.SecuritySchemes["DeletionReceipt"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "DeletionReceipt" };
        document.Components.SecuritySchemes["AdminBearer"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" };
        foreach (var (path, item) in document.Paths)
        {
            if (!path.StartsWith("/v1/", StringComparison.Ordinal)) continue;
            if (path is "/v1/events" or "/v1/members" or "/v1/members/link-email" or "/v1/members/lookup" or "/v1/members/lookup/phone"
                or "/v1/auth/phone/verifications" or "/v1/auth/phone/verification-checks") continue;
            if (path is "/v1/auth/challenge" or "/v1/auth/resolve" or "/v1/auth/sign-in" or "/v1/auth/sign-up") continue;
            var scheme = path == "/v1/auth/deletion-receipt" ? "DeletionReceipt" :
                path.StartsWith("/v1/admin", StringComparison.Ordinal) || path.StartsWith("/v1/platform-admin", StringComparison.Ordinal) ? "AdminBearer" : "MemberSession";
            if (item.Operations is null) continue;
            foreach (var operation in item.Operations.Values)
                operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(scheme, document)] = [] }];
        }
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var method = context.Description.HttpMethod;
        if (context.Description.RelativePath?.StartsWith("v1/", StringComparison.OrdinalIgnoreCase) == true
            && method is "POST" or "PUT" or "PATCH" or "DELETE" && !metadata.OfType<NoIdempotencyMetadata>().Any())
            AddHeaderParameter(operation, idempotencyKeyHeader, true, "Unique key for this logical mutation. Reuse the same key only when retrying the same request.", 128);

        if (context.Description.RelativePath == "v1/me/privacy-requests" && method == "POST")
            AddHeaderParameter(operation, "X-Deletion-Receipt", false, "Optional 32 random bytes in base64 for deletion recovery.", 44);
        if (context.Description.RelativePath == "v1/auth/deletion-receipt")
            AddHeaderParameter(operation, idempotencyKeyHeader, true, "Original deletion request key.", 128);

        if (metadata.OfType<IfMatchMetadata>().Any())
        {
            var adminMutation = context.Description.RelativePath?.StartsWith("v1/admin/", StringComparison.OrdinalIgnoreCase) == true
                || context.Description.RelativePath?.StartsWith("v1/platform-admin/", StringComparison.OrdinalIgnoreCase) == true;
            var fieldVisibility = context.Description.RelativePath?.StartsWith("v1/me/field-visibility/", StringComparison.OrdinalIgnoreCase) == true;
            AddHeaderParameter(operation, ifMatchHeader, adminMutation || fieldVisibility, adminMutation
                ? "Strong ETag returned with the latest admin resource representation."
                : fieldVisibility
                    ? "ETag of the field returned by GET /v1/me/field-visibility; \"0\" before the field is first saved."
                    : "ETag returned by GET /v1/me/profile. Required after the initial empty draft update.");
        }

        return Task.CompletedTask;
    });
});
builder.Services.AddHealthChecks();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Keep the gateway ceiling separate from shared per-phone limits in CoreService.
    options.AddPolicy(phoneSendRateLimit, context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 10, QueueLimit = 0, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, AutoReplenishment = true }));
    options.AddPolicy("InteractiveAuth", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }));
    options.AddPolicy("DeletionReceiptCheck", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }));
    options.AddPolicy(phoneCheckRateLimit, context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 1200, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 10, QueueLimit = 0, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, AutoReplenishment = true }));
    // Enough to check a large address book in batches, too slow to try every phone number.
    // Per member: behind the Azure ingress every caller shares one address.
    options.AddPolicy(contactMatchRateLimit, context => RateLimitPartition.GetSlidingWindowLimiter(
        context.User.FindFirst("member_id")?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(10), SegmentsPerWindow = 10, QueueLimit = 0, QueueProcessingOrder = QueueProcessingOrder.OldestFirst, AutoReplenishment = true }));
    options.OnRejected = async (context, ct) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers["Retry-After"] = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Error(context.HttpContext, 429, context.HttpContext.Request.Path == "/v1/auth/deletion-receipt" ? "DELETION_RECEIPT_RATE_LIMITED" :
            (context.HttpContext.Request.Path.StartsWithSegments("/v1/auth") && !context.HttpContext.Request.Path.StartsWithSegments("/v1/auth/phone")) ||
            context.HttpContext.Request.Path == "/auth/apple/callback" ? "AUTH_RATE_LIMITED" :
            context.HttpContext.Request.Path.StartsWithSegments("/v1/contacts") ? "CONTACT_MATCH_RATE_LIMITED" : "PHONE_VERIFICATION_RATE_LIMITED");
    };
});
// Realtime chat through Azure SignalR when SignalR:Endpoint is set (keyless, managed identity); in-process otherwise.
var signalR = builder.Services.AddSignalR();
var signalREndpoint = builder.Configuration["SignalR:Endpoint"];
var signalRRequired = builder.Configuration.GetValue<bool>("SignalR:Required");
if (signalRRequired && string.IsNullOrWhiteSpace(signalREndpoint))
    throw new InvalidOperationException("SignalR:Endpoint is required when SignalR:Required is enabled.");
if (!string.IsNullOrWhiteSpace(signalREndpoint))
{
    if (!Uri.TryCreate(signalREndpoint, UriKind.Absolute, out var signalRUri) || signalRUri.Scheme != Uri.UriSchemeHttps)
        throw new InvalidOperationException("SignalR:Endpoint must be an absolute HTTPS URI.");
    var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = builder.Configuration["SignalR:ManagedIdentityClientId"] });
    signalR.AddAzureSignalR(options => options.Endpoints = [new ServiceEndpoint(signalRUri, credential)]);
}
var connection = builder.Configuration.GetConnectionString("PostgreSql");
var local = string.IsNullOrWhiteSpace(connection);
if (local) builder.Services.AddDbContextPool<CoreDbContext>(o => o.UseInMemoryDatabase("olga-core-local"));
else
{
    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection!)
    {
        MaxPoolSize = builder.Configuration.GetValue<int?>("Database:MaxPoolSize")
            ?? new NpgsqlConnectionStringBuilder(connection!).MaxPoolSize
    }.ConnectionString));
    builder.Services.AddDbContextPool<CoreDbContext>((services, options) =>
        options.UseOlgaPostgreSql(services.GetRequiredService<NpgsqlDataSource>(), enableRetryOnFailure: true));
}
var identityMasterKey = local
    ? System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
    : ReadIdentityMasterKey(builder.Configuration);
builder.Services.AddSingleton(new LoginKeys(identityMasterKey));
builder.Services.AddSingleton(sp => new AppReviewAccess(builder.Configuration["AppReview:MemberId"],
    builder.Configuration["AppReview:Code"], sp.GetRequiredService<LoginKeys>(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<SocialIdentity>();
builder.Services.AddHttpClient("AppleRevocation", c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<ILoginRepository>(sp => new LoginRepository(
    sp.GetService<NpgsqlDataSource>() ?? throw new DomainException("DATABASE_UNAVAILABLE", 503)));
builder.Services.AddScoped<InteractiveAuth>();
builder.Services.AddSingleton<IIdentityProtector>(new AesIdentityProtector(identityMasterKey));
var twilioOptions = builder.Configuration.GetSection(TwilioVerifyOptions.SectionName).Get<TwilioVerifyOptions>() ?? new TwilioVerifyOptions();
if (twilioOptions.Enabled)
{
    if (twilioOptions.TokenTtlSeconds is < 120 or > 86400)
        throw new InvalidOperationException("Twilio TokenTtlSeconds must be from 120 to 86400.");
    if (twilioOptions.RateLimitName.Length > 64
        || twilioOptions.RateLimitName.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        throw new InvalidOperationException("Twilio RateLimitName must contain only ASCII letters, digits, or underscores and be at most 64 characters.");
    if (!IsTwilioSid(twilioOptions.AccountSid, "AC") || !IsTwilioSid(twilioOptions.ApiKeySid, "SK")
        || !IsTwilioSid(twilioOptions.VerifyServiceSid, "VA") || twilioOptions.ApiKeySecret.Length < 16
        || twilioOptions.ApiKeySecret.Any(char.IsWhiteSpace))
        throw new InvalidOperationException("Twilio AccountSid, ApiKeySid, ApiKeySecret, and VerifyServiceSid must be valid when Twilio is enabled.");
    builder.Services.AddHttpClient<IPhoneVerificationProvider, TwilioPhoneVerificationProvider>(client =>
    {
        client.BaseAddress = new Uri("https://verify.twilio.com/");
        client.Timeout = TimeSpan.FromSeconds(10);
    });
}
builder.Services.AddSingleton(twilioOptions);
builder.Services.AddSingleton(identityMasterKey);
var chatFileOptions = builder.Configuration.GetSection(ChatFileOptions.SectionName).Get<ChatFileOptions>() ?? new ChatFileOptions();
builder.Services.AddSingleton(chatFileOptions);
if (local) builder.Services.AddSingleton<IChatFileStorage, InMemoryChatFileStorage>();
else builder.Services.AddSingleton<IChatFileStorage, AzureChatFileStorage>();
if (local) builder.Services.AddSingleton<IProfileImageStorage, InMemoryProfileImageStorage>();
else builder.Services.AddSingleton<IProfileImageStorage, AzureProfileImageStorage>();
builder.Services.AddScoped<ICoreStore>(sp => sp.GetRequiredService<CoreDbContext>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ChatTypingThrottle>();
builder.Services.AddSingleton<IChatTypingPublisher, SignalRChatTypingPublisher>();
builder.Services.AddScoped<ICoreService, CoreService>();
builder.Services.AddScoped<IMemberSessionRepository, MemberSessionRepository>();
builder.Services.AddScoped<MemberSessionService>();
var sessionDays = builder.Configuration.GetValue("MemberSessions:LifetimeDays", 7);
if (sessionDays is < 1 or > 30) throw new InvalidOperationException("MemberSessions:LifetimeDays must be between 1 and 30.");
builder.Services.AddSingleton(new MemberSessionOptions(sessionDays));
builder.Services.AddScoped<AdminEventService>();
builder.Services.AddScoped<IAdminEventService>(sp => sp.GetRequiredService<AdminEventService>());
builder.Services.AddScoped<VenueImageService>();
builder.Services.AddScoped<IEventAuthoringService>(sp => sp.GetRequiredService<AdminEventService>());
builder.Services.AddScoped<IHostedEventService, HostedEventService>();
builder.Services.AddScoped<EventCommandReplay>();
builder.Services.AddScoped<DeletionReceiptService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IAdminContextService, AdminContextService>();
builder.Services.AddScoped<IAdminAuditService, AdminAuditService>();
builder.Services.AddScoped<ICommunityAdminRepository, CommunityAdminRepository>();
builder.Services.AddScoped<CommunityAdminService>();
if (provisioningOptions is not null)
{
    if (local) throw new InvalidOperationException("Admin provisioning requires PostgreSQL.");
    builder.Services.AddSingleton(provisioningOptions);
    builder.Services.AddSingleton<Azure.Core.TokenCredential>(new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(provisioningOptions.ManagedIdentityClientId.ToString("D"))));
    builder.Services.AddHttpClient<IAdminDirectory, EntraAdminDirectory>(client => client.Timeout = TimeSpan.FromSeconds(10))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    builder.Services.AddScoped<IAdminProvisioningRepository, AdminProvisioningRepository>();
    builder.Services.AddScoped<AdminProvisioningService>();
}
// PostgreSQL-only features resolve their data source on demand so the in-memory host can start.
builder.Services.AddScoped<ISocialCapitalRepository>(sp => new NpgsqlSocialCapitalRepository(
    sp.GetService<NpgsqlDataSource>() ?? throw new DomainException("DATABASE_UNAVAILABLE", 503),
    sp.GetRequiredService<IIdentityProtector>()));
if (!local) builder.Services.AddScoped<IExportContactRepository>(sp => sp.GetRequiredService<ISocialCapitalRepository>());
builder.Services.AddScoped<ISocialCapitalService, SocialCapitalService>();
builder.Services.AddScoped<ISciAdminRepository>(sp => new NpgsqlSciAdminRepository(
    sp.GetService<NpgsqlDataSource>() ?? throw new DomainException("DATABASE_UNAVAILABLE", 503)));
builder.Services.AddScoped<ISciAdminService, SciAdminService>();
builder.Services.AddScoped<IMemberEntraIdentityRepository>(sp => new NpgsqlMemberEntraIdentityRepository(
    sp.GetService<NpgsqlDataSource>() ?? throw new DomainException("DATABASE_UNAVAILABLE", 503)));
builder.Services.AddScoped<MemberEntraIdentityService>();
builder.Services.Configure<InviteLinkOptions>(builder.Configuration.GetSection(InviteLinkOptions.SectionName));

builder.Services.AddScoped<ErrorMonitorService>();
builder.Services.AddHttpClient<IErrorMonitorRepository, AzureErrorMonitorRepository>(client =>
    client.Timeout = TimeSpan.FromSeconds(12));

var app = builder.Build();
if (app.Environment.IsProduction()) app.UseMiddleware<AzureIngressHstsMiddleware>();
app.UseCors(adminCorsPolicy);
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Correlation-Id"] = context.TraceIdentifier;
    try { await next(); }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        if (!context.Response.HasStarted) context.Response.StatusCode = 499;
    }
    catch (DomainException ex) { await Error(context, ex.StatusCode, ex.Code, details: ex.Details); }
    catch (DbUpdateConcurrencyException) { await Error(context, 409, "RESOURCE_VERSION_CONFLICT"); }
    catch (DbUpdateException ex) when (PostgreSqlConfiguration.IsUniqueViolation(ex)) { await Error(context, 409, "RESOURCE_CONFLICT"); }
    catch (DbUpdateException ex) when (PostgreSqlConfiguration.IsForeignKeyViolation(ex)) { await Error(context, 409, "RESOURCE_REFERENCE_NOT_FOUND"); }
    catch (DbUpdateException ex) when (PostgreSqlConfiguration.IsCheckViolation(ex))
    {
        app.Logger.LogWarning(ex, "Database rule rejected {Method} {Path}; correlation ID {CorrelationId}", context.Request.Method, context.Request.Path, context.TraceIdentifier);
        await Error(context, 409, "RESOURCE_STATE_CONFLICT");
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { await Error(context, 409, "IDEMPOTENCY_KEY_REUSED"); }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation) { await Error(context, 409, "RESOURCE_REFERENCE_NOT_FOUND"); }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation) { await Error(context, 409, "RESOURCE_STATE_CONFLICT"); }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege) { await Error(context, 403, "RESOURCE_FORBIDDEN"); }
    catch (PostgresException ex) when (ex.SqlState == "P0002") { await Error(context, 404, "RESOURCE_NOT_FOUND"); }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InvalidParameterValue) { await Error(context, 400, "REQUEST_INVALID"); }
    catch (Exception ex) when (PostgreSqlConfiguration.IsUnavailable(ex)) { await Error(context, 503, "DATABASE_UNAVAILABLE"); }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Unhandled exception for {Method} {Path}; correlation ID {CorrelationId}", context.Request.Method, context.Request.Path, context.TraceIdentifier);
        await Error(context, 500, "INTERNAL_ERROR", ex, includeExceptionDetails);
    }
    finally
    {
        // Include early authorization failures and replays. Never log the proof,
        // request body, member ID, or idempotency key.
        if (context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "CreatePrivacyRequest")
        {
            var status = context.Response.StatusCode;
            app.Logger.Log(status >= 400 ? LogLevel.Warning : LogLevel.Information,
                "POST /v1/me/privacy-requests status {StatusCode} code {Code} correlation ID {CorrelationId}",
                status, context.Items["PrivacyErrorCode"] ?? (status >= 400 ? "REQUEST_REJECTED" : "ACCEPTED"), context.TraceIdentifier);
        }
    }
});
app.UseAuthentication();
// Public event listings can personalise only from a verified session.
app.Use(async (context, next) =>
{
    if (context.Request.Headers.Authorization.ToString().StartsWith("Bearer olg_", StringComparison.OrdinalIgnoreCase))
    {
        var result = await context.AuthenticateAsync(MemberSessionHandler.SchemeName);
        if (result.Succeeded) context.User = result.Principal!;
    }
    await next();
});
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (DomainException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
    {
        await AuditDeniedAdminOperationAsync(context);
        throw;
    }
    if (context.Response.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        await AuditDeniedAdminOperationAsync(context);
});

async Task AuditDeniedAdminOperationAsync(HttpContext context)
{
    var adminPath = context.Request.Path.StartsWithSegments("/v1/admin") || context.Request.Path.StartsWithSegments("/v1/platform-admin");
    if (!adminPath || context.User.Identity?.IsAuthenticated != true) return;
    try
    {
        var subject = context.User.FindFirst("oid")?.Value ?? context.User.FindFirst("sub")?.Value;
        var actorId = subject is null ? "unknown-admin" : $"ext_{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(subject))).ToLowerInvariant()[..60]}";
        try { actorId = (await context.RequestServices.GetRequiredService<IAdminContextService>().ResolveAsync(context.User, context.RequestAborted)).ActorId; }
        catch (DomainException) { }
        var requestedCommunityId = context.Request.RouteValues["communityId"]?.ToString();
        var auditCommunityId = requestedCommunityId is not null
            && context.RequestServices.GetRequiredService<CoreDbContext>().Communities.Any(value => value.CommunityId == requestedCommunityId)
                ? requestedCommunityId
                : null;
        await context.RequestServices.GetRequiredService<IAdminAuditService>().AppendAsync(
            actorId,
            auditCommunityId,
            "ADMIN_OPERATION_DENIED",
            "HTTP_ROUTE",
            null,
            context.TraceIdentifier,
            context.RequestAborted,
            "DENIED");
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Could not append denied admin-operation audit event for {Path}", context.Request.Path);
    }
}
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var venueImageUpload = context.Request.Method == "PUT" && context.Request.Path.StartsWithSegments("/v1/admin/communities")
        && context.Request.Path.Value?.EndsWith("/image", StringComparison.OrdinalIgnoreCase) == true;
    var requestLimit = context.Request.Path.StartsWithSegments("/v1/me/profile-picture") || venueImageUpload ? 5_500_000
        : IsChatAttachmentUpload(context.Request.Path) ? chatFileOptions.MaxBytes + 512_000
        : 256_000;
    if (context.Request.ContentLength > requestLimit) { await Error(context, 413, "PAYLOAD_TOO_LARGE"); return; }
    var idempotencyKey = context.Request.Headers[idempotencyKeyHeader].ToString();
    // Endpoint metadata is the source of truth for replay-safe POST exceptions documented by OpenAPI.
    if (context.Request.Path.StartsWithSegments("/v1") && !context.Request.Path.StartsWithSegments(ChatRealtime.HubPath) && !IsTypingSignal(context.Request.Path) && !IsInvitationOpen(context.Request.Path)
        && context.GetEndpoint()?.Metadata.GetMetadata<NoIdempotencyMetadata>() is null
        && context.Request.Method is not ("GET" or "HEAD" or "OPTIONS") && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128))
    {
        await Error(context, 400, "IDEMPOTENCY_KEY_REQUIRED");
        return;
    }
    var actorId = OptionalMember(context);
    if (actorId is null && context.User.Identity?.IsAuthenticated == true)
        actorId = context.RequestServices.GetRequiredService<IAdminContextService>().ResolveActorId(context.User);
    using var actor = CurrentActor.Use(actorId ?? "auth-bootstrap");
    await next();
});
app.MapOpenApi("/swagger/{documentName}/swagger.json");
app.UseSwaggerUI(options =>
{
    options.RoutePrefix = "swagger";
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "OLGA Core API v1");
});
app.MapHealthChecks("/health");
app.MapInviteLinks();
app.MapHub<ChatHub>(ChatRealtime.HubPath).RequireAuthorization("MemberAccess");
app.MapGet("/ready", async (CoreDbContext db, CancellationToken ct) => await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503))
    .WithName("GetReadiness").WithTags("Operations").Produces(200).Produces(503);

var v1 = app.MapGroup("/v1").RequireAuthorization("MemberAccess");
var memberV1 = app.MapGroup("/v1").RequireAuthorization("MemberAccess").WithMetadata(new MemberContextMetadata());
memberV1.MapPost("/ventures", async (HttpContext c, VentureCreateRequest body, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.CreateVentureAsync(Member(c), body, ct); c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/ventures/{value.VentureId}", value);
}).WithName("CreateVenture").WithTags("Social capital").Produces<VentureResponse>(201);
memberV1.MapGet("/ventures", async (HttpContext c, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.ListVenturesAsync(Member(c), ct)))
    .WithName("ListVentures").WithTags("Social capital").Produces<IReadOnlyList<VentureResponse>>(200);
memberV1.MapGet("/ventures/{ventureId}", async (HttpContext c, string ventureId, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.GetVentureAsync(Member(c), ventureId, ct); c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("GetVenture").WithTags("Social capital").Produces<VentureResponse>(200).Produces<ApiError>(404);
memberV1.MapPost("/contacts/imports", async (HttpContext c, ContactImportRequest body, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.ImportContactsAsync(Member(c), body, ct)))
    .WithName("ImportContacts").WithTags("Social capital").Produces<ContactImportResponse>(200);
memberV1.MapPost("/contacts/matches", async (HttpContext c, ContactMatchRequest body, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.MatchContactsAsync(Member(c), body, ct)))
    .WithName("MatchContacts").WithTags("Social capital").RequireRateLimiting(contactMatchRateLimit)
    .Produces<ContactMatchListResponse>(200).Produces<ApiError>(400).Produces<ApiError>(429);
memberV1.MapPost("/invite-batches", async (HttpContext c, InviteBatchCreateRequest body, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.CreateInviteBatchAsync(Member(c), body, Idempotency(c), ct); c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/invite-batches/{value.BatchId}", value);
}).WithName("CreateInviteBatch").WithTags("Social capital").Produces<InviteBatchResponse>(201);
memberV1.MapPost("/invitations/{token}/accept", async (HttpContext c, string token, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.AcceptInvitationAsync(Member(c), token, Idempotency(c), ct)))
    .WithName("AcceptInvitation").WithTags("Social capital").Produces<InvitationAcceptResponse>(200);
memberV1.MapGet("/sci/contacts", async (HttpContext c, string? cursor, int? limit, string? band,
    [FromQuery(Name = "contact_member_id")] string? contactMemberId, [FromQuery(Name = "link_id")] string? linkId,
    ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetSciAsync(Member(c), cursor, limit ?? 50, ct, band, contactMemberId, linkId)))
    .WithName("GetSocialCapitalIndex").WithTags("Social capital").Produces<SciContactPage>(200);
memberV1.MapGet("/sci/summary", async (HttpContext c, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.GetSciSummaryAsync(Member(c), ct); c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithName("GetSocialCapitalSummary").WithTags("Social capital").Produces<SciSummaryResponse>(200);
memberV1.MapGet("/sci/history", async (HttpContext c, string? range, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetSciHistoryAsync(Member(c), range, ct)))
    .WithName("GetSocialCapitalHistory").WithTags("Social capital").Produces<SciHistoryResponse>(200).Produces<ApiError>(400);
memberV1.MapGet("/sci/reach-out", async (HttpContext c, string? cursor, int? limit, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetReachOutAsync(Member(c), cursor, limit ?? 3, ct)))
    .WithName("GetSciReachOut").WithTags("Social capital").Produces<SciReachOutPage>(200);
memberV1.MapGet("/me/discovery-preference", async (HttpContext c, ISocialCapitalService s, CancellationToken ct) =>
    { var value=await s.GetDiscoveryPreferenceAsync(Member(c),ct); c.Response.Headers.ETag=value.ETag; return Results.Ok(value); })
    .WithName("GetDiscoveryPreference").WithTags("Privacy").Produces<MemberDiscoveryPreferenceResponse>(200);
memberV1.MapPut("/me/discovery-preference", async (HttpContext c, MemberDiscoveryPreferenceRequest body, ISocialCapitalService s, CancellationToken ct) =>
    { var value=await s.SaveDiscoveryPreferenceAsync(Member(c),body,c.Request.Headers[ifMatchHeader].ToString(),ct); c.Response.Headers.ETag=value.ETag; return Results.Ok(value); })
    .WithMetadata(new IfMatchMetadata()).WithName("SaveDiscoveryPreference").WithTags("Privacy").Produces<MemberDiscoveryPreferenceResponse>(200);
memberV1.MapGet("/me/field-visibility", async (HttpContext c, ICoreService s, CancellationToken ct) =>
    { var value = await s.GetFieldVisibilityAsync(Member(c), ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value); })
    .WithName("GetFieldVisibility").WithTags("Privacy").Produces<FieldVisibilityPage>(200);
memberV1.MapPut("/me/field-visibility/{fieldCode}", async (HttpContext c, string fieldCode, FieldVisibilityUpdateRequest body, ICoreService s, CancellationToken ct) =>
    { var value = await s.SetFieldVisibilityAsync(Member(c), fieldCode, body, c.Request.Headers[ifMatchHeader].ToString(), c.TraceIdentifier, ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value); })
    .WithMetadata(new IfMatchMetadata()).WithName("SetFieldVisibility").WithTags("Privacy").Produces<FieldVisibilityResponse>(200)
    .Produces<ApiError>(400).Produces<ApiError>(412).Produces<ApiError>(428);
memberV1.MapGet("/notifications",async(HttpContext c,string? cursor,int? limit,ISocialCapitalService s,CancellationToken ct)=>
    Results.Ok(await s.GetInAppNotificationsAsync(Member(c),cursor,limit??20,ct)))
    .WithName("GetInAppNotifications").WithTags("Notifications").Produces<InAppNotificationPage>(200);
memberV1.MapGet("/meeting-confirmations", async (HttpContext c, string? cursor, int? limit, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetInteractionsAsync(Member(c), null, true, cursor, limit ?? 20, ct)))
    .WithName("ListPendingMeetingConfirmations").WithTags("Social capital").Produces<RelationshipInteractionPage>(200);
memberV1.MapGet("/meeting-confirmations/{commitId}", async (HttpContext c, string commitId, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.GetMeetingAsync(Member(c), commitId, ct);
    if (value.ETag is not null) c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("GetMeetingConfirmation").WithTags("Social capital").Produces<RelationshipInteractionResponse>(200).Produces<ApiError>(404);
memberV1.MapPost("/meeting-confirmations/{commitId}/responses", async (HttpContext c, string commitId, MeetingResponseRequest body, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.RespondToMeetingAsync(Member(c), commitId, body, Idempotency(c), ct);
    if (value.ETag is not null) c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("RespondToMeeting").WithTags("Social capital").Produces<RelationshipInteractionResponse>(200)
    .Produces<ApiError>(400).Produces<ApiError>(404).Produces<ApiError>(409);
memberV1.MapGet("/contacts/{contactMemberId}/interactions", async (HttpContext c, string contactMemberId, string? cursor, int? limit, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetInteractionsAsync(Member(c), contactMemberId, false, cursor, limit ?? 20, ct)))
    .WithName("ListContactInteractions").WithTags("Social capital").Produces<RelationshipInteractionPage>(200);
memberV1.MapPost("/relationship-outcomes", async (HttpContext c, RelationshipOutcomeCreateRequest body, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.CreateOutcomeAsync(Member(c), body, Idempotency(c), ct); c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/relationship-outcomes/{value.OutcomeId}", value);
}).WithName("CreateRelationshipOutcome").WithTags("Social capital").Produces<RelationshipOutcomeResponse>(201);
memberV1.MapPost("/relationship-outcomes/{outcomeId}/decisions", async (HttpContext c, string outcomeId, RelationshipOutcomeDecisionRequest body, ISocialCapitalService s, CancellationToken ct) =>
{
    var value = await s.DecideOutcomeAsync(Member(c), outcomeId, body, Idempotency(c), ct); c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("DecideRelationshipOutcome").WithTags("Social capital").Produces<RelationshipOutcomeResponse>(200);
memberV1.MapGet("/contacts", async (HttpContext c, string? cursor, int? limit, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.ListContactsAsync(Member(c), cursor, limit ?? 50, ct)))
    .WithName("ListImportedContacts").WithTags("Social capital").Produces<ImportedContactPage>(200);
memberV1.MapGet("/invite-batches/{batchId}", async (HttpContext c, string batchId, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.GetInviteBatchAsync(Member(c), batchId, ct)))
    .WithName("GetInviteBatch").WithTags("Social capital").Produces<InviteBatchDetailResponse>(200).Produces<ApiError>(404);
memberV1.MapPost("/invitations/{invitationId}/resend", async (HttpContext c, string invitationId, InvitationResendRequest? body, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.ResendInvitationAsync(Member(c), invitationId, body ?? new InvitationResendRequest(), Idempotency(c), ct)))
    .WithName("ResendInvitation").WithTags("Social capital").Produces<InvitationDispatch>(200).Produces<ApiError>(404).Produces<ApiError>(409);
memberV1.MapPost("/invitations/{token}/open", async (HttpContext c, string token, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.OpenInvitationAsync(Member(c), token, ct)))
    // Only flips APPROVED to OPENED once, so a replay is harmless and needs no Idempotency-Key.
    .WithName("OpenInvitation").WithTags("Social capital").WithMetadata(new NoIdempotencyMetadata()).Produces<InvitationPreviewResponse>(200).Produces<ApiError>(404);
memberV1.MapGet("/me/invitations", async (HttpContext c, string? cursor, int? limit, ISocialCapitalService s, CancellationToken ct) =>
{
    var page = await s.ListPendingInvitationsAsync(Member(c), cursor, limit ?? 50, ct);
    // Keep the array contract for existing app versions.
    return limit is null && cursor is null ? Results.Ok(page.Items) : Results.Ok(page);
})
    .WithName("ListPendingInvitations").WithTags("Social capital").Produces<IReadOnlyList<PendingInvitationResponse>>(200);
memberV1.MapPost("/me/invitations/{invitationId}/accept", async (HttpContext c, string invitationId, ISocialCapitalService s, CancellationToken ct) =>
    Results.Ok(await s.AcceptPendingInvitationAsync(Member(c), invitationId, Idempotency(c), ct)))
    .WithName("AcceptPendingInvitation").WithTags("Social capital").Produces<InvitationAcceptResponse>(200).Produces<ApiError>(404);
memberV1.MapPost("/invitations/{invitationId}/revoke", async (HttpContext c, string invitationId, ISocialCapitalService s, CancellationToken ct) =>
{
    await s.RevokeInvitationAsync(Member(c), invitationId, ct);
    return Results.NoContent();
}).WithName("RevokeInvitation").WithTags("Social capital").Produces(204).Produces<ApiError>(404).Produces<ApiError>(409);
memberV1.MapDelete("/contacts/{linkId}", async (HttpContext c, string linkId, ISocialCapitalService s, CancellationToken ct) =>
{
    await s.DeleteContactAsync(Member(c), linkId, ct);
    return Results.NoContent();
}).WithName("DeleteImportedContact").WithTags("Social capital").Produces(204).Produces<ApiError>(409);
var loginRoutes = v1.MapGroup("/auth").AllowAnonymous().WithTags("Interactive authentication")
    .RequireRateLimiting("InteractiveAuth");
loginRoutes.MapPost("/challenge", (HttpContext c, LoginKeys keys, SocialIdentity social, TimeProvider clock, AppReviewAccess review) =>
{
    c.Response.Headers.CacheControl = "no-store";
    return Results.Ok(keys.Challenge(clock) with
    {
        GoogleAudience = builder.Configuration["SocialAuth:GoogleAudience"],
        AppleEnabled = social.AppleEnabled,
        AppReviewEnabled = c.Request.Query["app_review"] == "true" ? review.Enabled : null
    });
}).WithName("CreateLoginChallenge").Produces<LoginChallenge>(200);
loginRoutes.MapPost("/resolve", async (HttpContext c, LoginProof proof, InteractiveAuth auth, SocialIdentity social, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    var hash = LoginKeys.TicketHash(proof.Ticket);
    if (proof.Provider == AppReviewAccess.Provider)
        await auth.ResolveReviewAsync(hash, proof.Value, proof.VerificationToken, ct);
    else if (proof.Provider != "APPLE_WEB")
    {
        if (string.IsNullOrWhiteSpace(proof.VerificationToken)) throw new DomainException("VERIFICATION_REQUIRED", 403);
        VerifiedLogin login;
        switch (proof.Provider)
        {
            case "EMAIL":
                await RequireFreshContactEmailAsync(c, new("EMAIL", proof.Value ?? "", proof.VerificationToken), ct);
                var identity = c.Items["VerifiedEntraIdentity"] as System.Security.Claims.ClaimsIdentity;
                if (!Guid.TryParse(identity?.FindFirst("tid")?.Value, out var tenant) ||
                    !Guid.TryParse(identity?.FindFirst("oid")?.Value, out var objectId))
                    throw new DomainException("ENTRA_IDENTITY_REQUIRED", 403);
                login = new("EMAIL", proof.Value!, Tenant: tenant, ObjectId: objectId);
                break;
            case "PHONE":
                if (string.IsNullOrEmpty(proof.Value) ||
                    c.RequestServices.GetService<IPhoneVerificationProvider>()?.ValidateProof(proof.Value, proof.VerificationToken) != true)
                    throw new DomainException("PHONE_VERIFICATION_INVALID", 403);
                login = new("PHONE", proof.Value);
                break;
            case "GOOGLE" or "APPLE":
                login = await social.VerifyAsync(proof.Provider, proof.VerificationToken, hash, proof.AuthorizationCode, false, ct);
                break;
            default: throw new DomainException("INVALID_PROVIDER");
        }
        await auth.ResolveAsync(hash, login, proof.VerificationToken, ct);
    }
    return Results.Ok(await auth.InspectAsync(proof.Ticket, ct));
}).WithName("ResolveLoginIdentity").Produces<LoginResolution>(200);
foreach (var create in new[] { false, true })
{
    loginRoutes.MapPost(create ? "/sign-up" : "/sign-in", async (HttpContext c, LoginConfirmation body, InteractiveAuth auth, CancellationToken ct) =>
    {
        c.Response.Headers.CacheControl = "no-store";
        var value = await auth.CompleteAsync(body, create, Idempotency(c), defaultCommunityId, ct);
        c.Response.Headers.ETag = value.ETag;
        return Results.Ok(value);
    }).WithName(create ? "ConfirmSignUp" : "ConfirmSignIn").Produces<MemberLookupResponse>(200);
}

// Apple's cross-platform form_post cannot supply OLGA headers. Only the app holds the ticket.
app.MapPost("/auth/apple/callback", async (HttpContext c, InteractiveAuth auth, SocialIdentity social,
    LoginKeys keys, TimeProvider clock, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    if (!c.Request.HasFormContentType) return Results.BadRequest();
    var form = await c.Request.ReadFormAsync(ct);
    var nonce = keys.AppleNonce(form["state"].ToString(), clock);
    var outcome = "cancel";
    if (form["id_token"].ToString() is { Length: > 0 } token)
    {
        try
        {
            var login = await social.VerifyAsync("APPLE", token, nonce, form["code"].ToString(), true, ct);
            if (string.IsNullOrWhiteSpace(login.Name))
                login = login with { Name = SocialIdentity.AppleDisplayName(form["user"].ToString()) };
            await auth.ResolveAsync(nonce, login, token, ct);
            outcome = "complete";
        }
        catch (DomainException e)
        {
            outcome = e.Code switch
            {
                "MEMBER_DELETION_PENDING" => "pending",
                "MEMBER_IDENTITY_ALREADY_LINKED" => "linked",
                _ => "failed"
            };
        }
    }
    var scheme = builder.Configuration["InviteLinks:Scheme"] == "olgaapp-dev" ? "olgaapp-dev" : "olgaapp";
    return Results.Redirect($"{scheme}://apple/{outcome}");
}).AllowAnonymous().RequireRateLimiting("InteractiveAuth").ExcludeFromDescription();

v1.MapPost("/members", async (HttpContext c, MemberCreateRequest body, ICoreService s, CancellationToken ct) =>
{
    if (!string.IsNullOrWhiteSpace(body.Email))
        await RequireVerifiedEmailAsync(c, body.Email);
    if (string.IsNullOrWhiteSpace(body.Email) && (string.IsNullOrWhiteSpace(body.Phone) || string.IsNullOrWhiteSpace(body.PhoneVerificationToken)))
        throw new DomainException("MEMBER_VERIFICATION_REQUIRED", 403);
    var value = await s.RegisterMemberAsync(defaultCommunityId, body, Idempotency(c), ct);
    if (!string.IsNullOrWhiteSpace(body.Email)) await BindVerifiedEntraAsync(c, value.MemberId, body.Email, ct);
    var session = await c.RequestServices.GetRequiredService<MemberSessionService>().IssueAsync(value.MemberId, string.IsNullOrWhiteSpace(body.Email) ? "PHONE" : "ENTRA", ct);
    value = value with { SessionToken = session.Token, SessionExpiresAt = session.ExpiresAt };
    c.Response.Headers.CacheControl = "no-store";
    c.Response.Headers.ETag = value.ETag;
    return Results.Created("/v1/me/profile", value);
})
    .AllowAnonymous().WithName("RegisterMember").WithTags("Members").Produces<MemberRegistrationResponse>(201).Produces<ApiError>(403);
v1.MapPost("/members/link-email", async (HttpContext c, LinkVerifiedEmailRequest body, ICoreService s, CancellationToken ct) =>
{
    await RequireVerifiedEmailAsync(c, body.Email);
    var value = await s.LinkVerifiedEmailAsync(body, Idempotency(c), ct);
    if (!string.IsNullOrWhiteSpace(body.Email)) await BindVerifiedEntraAsync(c, value.MemberId, body.Email, ct);
    var session = await c.RequestServices.GetRequiredService<MemberSessionService>().IssueAsync(value.MemberId, "ENTRA", ct);
    value = value with { SessionToken = session.Token, SessionExpiresAt = session.ExpiresAt };
    c.Response.Headers.CacheControl = "no-store";
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).AllowAnonymous().WithName("LinkVerifiedMemberEmail").WithTags("Members").Produces<MemberLookupResponse>(200).Produces<ApiError>(403).Produces<ApiError>(404).Produces<ApiError>(409);
v1.MapPost("/members/lookup", async (HttpContext c, MemberLookupRequest body, ICoreService s, CancellationToken ct) =>
{
    await RequireVerifiedEmailAsync(c, body.Email);
    var value = await s.LookupMemberByEmailAsync(body, ct, true);
    if (!string.IsNullOrWhiteSpace(body.Email)) await BindVerifiedEntraAsync(c, value.MemberId, body.Email, ct);
    var session = await c.RequestServices.GetRequiredService<MemberSessionService>().IssueAsync(value.MemberId, "ENTRA", ct);
    value = value with { SessionToken = session.Token, SessionExpiresAt = session.ExpiresAt };
    c.Response.Headers.CacheControl = "no-store";
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .AllowAnonymous().WithName("LookupMember").WithTags("Members").Produces<MemberLookupResponse>(200).Produces<ApiError>(403).Produces<ApiError>(404);
v1.MapPost("/members/lookup/phone", async (HttpContext c, PhoneMemberLookupRequest body, ICoreService s, CancellationToken ct) =>
{
    var value = await s.LookupMemberByPhoneAsync(body, ct);
    var session = await c.RequestServices.GetRequiredService<MemberSessionService>().IssueAsync(value.MemberId, "PHONE", ct);
    value = value with { SessionToken = session.Token, SessionExpiresAt = session.ExpiresAt };
    c.Response.Headers.CacheControl = "no-store";
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .AllowAnonymous().WithName("LookupMemberByPhone").WithTags("Phone authentication").Produces<MemberLookupResponse>(200).Produces<ApiError>(403).Produces<ApiError>(404);
v1.MapPost("/auth/phone/verifications", async (HttpContext c, PhoneVerificationStartRequest body, ICoreService s, CancellationToken ct) =>
    Results.Accepted(value: await s.StartPhoneVerificationAsync(body, Idempotency(c), ct)))
    .RequireRateLimiting(phoneSendRateLimit)
    .AddEndpointFilter<PhoneVerificationRateLimitFilter>()
    .AllowAnonymous().WithName("StartPhoneVerification").WithTags("Phone authentication").Produces<PhoneVerificationStartResponse>(202).Produces(422).Produces(429).Produces(503);
v1.MapPost("/auth/phone/verification-checks", async (HttpContext c, PhoneVerificationCheckRequest body, ICoreService s, CancellationToken ct) =>
    Results.Ok(await s.CheckPhoneVerificationAsync(body, Idempotency(c), ct)))
    .RequireRateLimiting(phoneCheckRateLimit)
    .AddEndpointFilter<PhoneVerificationRateLimitFilter>()
    .AllowAnonymous().WithName("CheckPhoneVerification").WithTags("Phone authentication").Produces<PhoneVerificationCheckResponse>(200).Produces(429).Produces(503);
memberV1.MapDelete("/auth/session", async (HttpContext c, MemberSessionService sessions, CancellationToken ct) =>
{
    await sessions.RevokeAsync(Member(c), c.User.FindFirst("session_id")!.Value, ct);
    return Results.NoContent();
}).WithName("RevokeMemberSession").WithTags("Members").Produces(204);
var profileV1 = memberV1.MapGroup("/me/profile");
profileV1.AddEndpointFilter(async (invocationContext, next) =>
{
    var context = invocationContext.HttpContext;
    await context.RequestServices.GetRequiredService<ICoreService>().ProvisionMemberAsync(Member(context), context.RequestAborted);
    return await next(invocationContext);
});
profileV1.MapGet("", async (HttpContext c, ICoreService s, CancellationToken ct) => { var id = Member(c); var value = await s.GetOwnProfileAsync(id, ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value); })
    .WithName("GetOwnProfile").WithTags("Members").Produces<ProfileResponse>(200);
profileV1.MapPatch("", async (HttpContext c, ProfileUpdateRequest body, ICoreService s, CancellationToken ct) => { var value = await s.UpdateProfileAsync(Member(c), body, c.Request.Headers.IfMatch.FirstOrDefault(), ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value); })
    .WithMetadata(new IfMatchMetadata())
    .WithName("UpdateOwnProfile").WithTags("Members").Produces<ProfileResponse>(200);
memberV1.MapPut("/me/contact-identity", async (HttpContext c, MemberContactUpdateRequest body, ICoreService s, CancellationToken ct) =>
{
    var memberId = OptionalMember(c) ?? throw new DomainException("MEMBER_ID_REQUIRED", 403);
    foreach (var proof in new[] { body.Current, body.Contact })
    {
        if (proof is null) throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403);
        if (proof.Provider == "EMAIL")
        {
            await RequireFreshContactEmailAsync(c, proof, ct);
            if (proof == body.Current) await BindVerifiedEntraAsync(c, memberId, proof.Value, ct);
        }
    }
    var social = body.Current.Provider is "APPLE" or "GOOGLE"
        ? await c.RequestServices.GetRequiredService<InteractiveAuth>().VerifyOwnerAsync("contact", memberId,
            body.Current.Provider, body.Current.VerificationToken, Idempotency(c), ct)
        : null;
    var value = await s.UpdateContactAsync(memberId, body, Idempotency(c), c.Request.Headers.IfMatch.FirstOrDefault(), ct, social);
    if (body.Contact.Provider == "EMAIL") await BindVerifiedEntraAsync(c, memberId, body.Contact.Value, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("UpdateVerifiedContact").WithTags("Members").Produces<ProfileResponse>(200).Produces<ApiError>(403).Produces<ApiError>(409);
memberV1.MapGet("/profile-industries", async (ICoreService s, CancellationToken ct) => Results.Ok(await s.GetIndustriesAsync(ct)))
    .WithName("GetProfileIndustries").WithTags("Members").Produces<IReadOnlyList<IndustryResponse>>(200);
memberV1.MapGet("/profile-industries/{sectorCode}/questionnaire", async (string sectorCode, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetIndustryQuestionnaireAsync(sectorCode, ct)))
    .WithName("GetIndustryQuestionnaire").WithTags("Members").Produces<IndustryQuestionnaireResponse>(200).Produces<ApiError>(404);
profileV1.MapGet("/industry-questionnaire", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetMemberIndustryQuestionnaireAsync(Member(c), ct)))
    .WithName("GetOwnIndustryQuestionnaire").WithTags("Members").Produces<MemberIndustryQuestionnaireResponse>(200).Produces<ApiError>(404);
profileV1.MapPut("/industry-questionnaire", async (HttpContext c, IndustryQuestionnaireSubmitRequest body, ICoreService s, CancellationToken ct) =>
{
    var value = await s.SaveIndustryQuestionnaireAsync(Member(c), body, Idempotency(c), c.Request.Headers.IfMatch.FirstOrDefault(), ct);
    c.Response.Headers.ETag = value.ProfileETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata())
    .WithName("SaveIndustryQuestionnaire").WithTags("Members").Produces<IndustryQuestionnaireSubmissionResponse>(200).Produces<ApiError>(409);
memberV1.MapPut("/me/profile-picture", async (HttpContext c, ICoreService s, CancellationToken ct) =>
{
    if (!c.Request.HasFormContentType) throw new DomainException("PROFILE_IMAGE_MULTIPART_REQUIRED", 415);
    var form = await c.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? (form.Files.Count == 1 ? form.Files[0] : null)
        ?? throw new DomainException("PROFILE_IMAGE_REQUIRED");
    await using var content = file.OpenReadStream();
    var value = await s.UploadProfileImageAsync(Member(c), content, file.Length, file.ContentType, Idempotency(c), c.Request.Headers.IfMatch.FirstOrDefault(), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Accepted(value: value);
})
    .WithMetadata(new IfMatchMetadata(), new RequestSizeLimitAttribute(5_500_000))
    .DisableAntiforgery()
    .Accepts<IFormFile>("multipart/form-data")
    .WithName("UploadOwnProfileImage").WithTags("Members").Produces<ProfileImageUploadResponse>(202).Produces<ApiError>(413).Produces<ApiError>(415);
memberV1.MapDelete("/me/profile-picture", async (HttpContext c, ICoreService s, CancellationToken ct) =>
{
    var value = await s.DeleteProfileImageAsync(Member(c), Idempotency(c), c.Request.Headers.IfMatch.FirstOrDefault(), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata())
    .WithName("DeleteOwnProfileImage").WithTags("Members").Produces<ProfileResponse>(200);
memberV1.MapGet("/members/{memberId}", async (HttpContext c, string memberId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetVisibleProfileAsync(Member(c), memberId, ct)))
    .WithName("GetMemberProfile").WithTags("Members").Produces<ProfileResponse>(200);
memberV1.MapGet("/members/{memberId}/profile-picture", async (HttpContext c, string memberId, [FromQuery] string? size, ICoreService s, CancellationToken ct) =>
{
    var value = await s.GetVisibleProfileImageAsync(Member(c), memberId, size ?? "thumbnail", ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Stream(value.Content, value.ContentType, enableRangeProcessing: true);
})
    .WithName("GetMemberProfileImage").WithTags("Members").Produces<byte[]>(200, contentType: "image/webp").Produces<ApiError>(404);
memberV1.MapPost("/me/consents", async (HttpContext c, ConsentRequest body, ICoreService s, CancellationToken ct) => Results.Created("/v1/me/consents", await MemberEventWrite(c,
    "record-consent", "live:" + Member(c), body, 201, member => s.RecordConsentAsync(member, body, ct), ct)))
    .WithName("RecordConsent").WithTags("Members").Produces<ConsentResponse>(201);
memberV1.MapGet("/consent-policies/{purposeCode}", async (HttpContext c, string purposeCode, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetActiveConsentPolicyAsync(Member(c), purposeCode, ct)))
    .WithName("GetActiveConsentPolicy").WithTags("Members").Produces<ActiveConsentPolicyResponse>(200);
v1.MapGet("/events", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetEventsAsync(OptionalMember(c), ct)))
    .WithMetadata(new OptionalMemberContextMetadata())
    .AllowAnonymous().WithName("ListEvents").WithTags("Events").Produces<IReadOnlyList<EventResponse>>(200);
memberV1.MapGet("/me/events/history", async (HttpContext c, string? cursor, int? limit, ICoreService s, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "private, no-store";
    var memberId = OptionalMember(c) ?? throw new DomainException("MEMBER_ID_REQUIRED", 403);
    return Results.Ok(await s.PageEventHistoryAsync(memberId, cursor, limit, ct));
}).WithMetadata(new RequiredMemberContextMetadata()).WithName("PageMemberEventHistory").WithTags("Events").Produces<EventHistoryPage>(200);
memberV1.MapGet("/me/events/history/{eventId}", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "private, no-store";
    var memberId = OptionalMember(c) ?? throw new DomainException("MEMBER_ID_REQUIRED", 403);
    return Results.Ok(await s.GetEventHistoryAsync(memberId, eventId, ct));
}).WithMetadata(new RequiredMemberContextMetadata()).WithName("GetMemberEventHistory").WithTags("Events").Produces<EventResponse>(200);
memberV1.MapGet("/me/updates", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetUpdatesAsync(Member(c), ct)))
    .WithName("ListMemberUpdates").WithTags("Updates").Produces<IReadOnlyList<MemberUpdateResponse>>(200);
memberV1.MapGet("/venues", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetVenuesAsync(Member(c), ct)))
    .WithName("ListVenues").WithTags("Venues").Produces<IReadOnlyList<VenueResponse>>(200);
memberV1.MapGet("/venues/{venueId}", async (HttpContext c, string venueId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetVenueAsync(Member(c), venueId, ct)))
    .WithName("GetVenue").WithTags("Venues").Produces<VenueDetailResponse>(200).Produces<ApiError>(404);
v1.MapGet("/venues/{venueId}/image", async (HttpContext c, string venueId, VenueImageService images, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "private, no-store";
    c.Response.Headers["X-Content-Type-Options"] = "nosniff";

    var memberId = Member(c);

    try
    {
        var image = await images.ReadMemberApprovedAsync(memberId, venueId, ct);
        return Results.Stream(image.Content, "image/webp",
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue(image.ETag));
    }
    catch (Exception ex) when (ex is FileNotFoundException or Azure.RequestFailedException { Status: 404 })
    {
        throw new DomainException("VENUE_IMAGE_NOT_FOUND", 404);
    }
}).WithName("GetMemberVenueImage").WithTags("Venues").Produces<byte[]>(200, contentType: "image/webp")
    .Produces<ApiError>(401).Produces<ApiError>(404);
memberV1.MapGet("/events/{eventId}/attendees", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetEventAttendeesAsync(Member(c), eventId, ct)))
    .WithName("GetEventAttendees").WithTags("Events").Produces<EventAttendeesResponse>(200);
memberV1.MapPost("/events/{eventId}/register", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) => Results.Ok(await MemberEventWrite(c, "register", eventId, null, 200, member => s.RegisterAsync(member, eventId, ct), ct)))
    .WithName("RegisterForEvent").WithTags("Events").Produces<RegistrationResponse>(200);
memberV1.MapPost("/events/{eventId}/check-in", async (HttpContext c, string eventId, EventCheckInRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.CheckInAsync(Member(c), eventId, body, ct)))
    .WithName("CheckInToEvent").WithTags("Events").Produces<RegistrationResponse>(200).Produces<ApiError>(400).Produces<ApiError>(403).Produces<ApiError>(404).Produces<ApiError>(409);
memberV1.MapGet("/me/primary-intent", async (HttpContext c, ICoreService s, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    var goals = await s.PrimaryIntentAsync(Member(c), ct);
    if (goals.ETag is not null) c.Response.Headers.ETag = goals.ETag;
    return Results.Ok(goals);
}).WithName("GetPrimaryIntent").WithTags("Social capital").Produces<PrimaryIntentStatus>();
memberV1.MapDelete("/me/primary-intent", async (HttpContext c, ICoreService s, CancellationToken ct) =>
{
    await MemberEventWrite(c, "intent-remove", "live:" + Member(c), null, 204, async member =>
    {
        await s.RemovePrimaryIntentAsync(member, c.Request.Headers.IfMatch.ToString(), ct);
        return new { removed = true };
    }, ct);
    return Results.NoContent();
}).WithMetadata(new IfMatchMetadata()).WithName("RemovePrimaryIntent").WithTags("Social capital").Produces(204);
memberV1.MapPost("/sci/retry", async (HttpContext c, ICoreService s, CancellationToken ct) =>
    Results.Accepted(value: await MemberEventWrite(c, "sci-retry", "sci:" + Member(c), null, 202, async member =>
    {
        await s.RetryScoringAsync(member, ct);
        return new SciRetryResponse(Accepted: true);
    }, ct))).WithName("RetrySci").WithTags("Social capital").Produces<SciRetryResponse>(202);
memberV1.MapGet("/me/live-status", (HttpContext c, ICoreService s) =>
{
    var value = s.LiveStatus(Member(c));
    c.Response.Headers.CacheControl = "no-store";
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("GetLiveStatus").WithTags("Events").Produces<LiveStatusResponse>(200);
memberV1.MapPut("/me/live-preferences", async (HttpContext c, LivePreferenceUpdate body, ICoreService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "live-preferences", "live:" + Member(c), body, 200,
        member => s.SetLivePreferenceAsync(member, body, c.Request.Headers.IfMatch.ToString(), ct), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("SetLivePreferences").WithTags("Events").Produces<LiveStatusResponse>(200);
memberV1.MapPost("/me/share-intent", async (HttpContext c, ShareIntentRequest body, ICoreService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "share-intent", "live:" + Member(c), body, 200,
        member => s.ShareIntentAsync(member, body, c.Request.Headers.IfMatch.ToString(), ct), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("ShareIntent").WithTags("Events").Produces<LiveStatusResponse>(200);
memberV1.MapPost("/events/{eventId}/live-mode", async (HttpContext c, string eventId, LiveModeRequest body, ICoreService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "start-live", "live:" + Member(c), new { eventId, body }, 200,
        member => s.StartLiveModeAsync(member, eventId, body, ct), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithName("StartLiveMode").WithTags("Events").Produces<LiveModeResponse>(200);
memberV1.MapPost("/events/{eventId}/live-mode/extend", async (HttpContext c, string eventId, LiveModeExtendRequest body, ICoreService s, CancellationToken ct) =>
{
    var value = await s.ExtendLiveModeAsync(Member(c), eventId, body, Idempotency(c), ct, c.Request.Headers.IfMatch.FirstOrDefault());
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithName("ExtendLiveMode").WithTags("Events").Produces<LiveModeResponse>(200);
memberV1.MapDelete("/events/{eventId}/live-mode", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) => {
    var expected = c.Request.Query["session_id"].FirstOrDefault();
    await MemberEventWrite(c, "stop-live", "live:" + Member(c), new { eventId, expected }, 204, async member =>
    {
        await s.StopLiveModeAsync(member, eventId, ct, expected, c.Request.Headers.IfMatch.FirstOrDefault());
        return "stopped";
    }, ct);
    return Results.NoContent();
})
    .WithName("StopLiveMode").WithTags("Events").Produces(204);
memberV1.MapPost("/events/{eventId}/presence", async (HttpContext c, string eventId, PresenceRequest body, ICoreService s, CancellationToken ct) => { await s.RecordPresenceAsync(Member(c), eventId, body, ct); return Results.Accepted(); })
    .WithName("RecordPresence").WithTags("Events").Produces(202);
memberV1.MapGet("/me/hosted-events", async (HttpContext c, IHostedEventService s, CancellationToken ct) => Results.Ok(await s.ListAsync(Member(c), ct)))
    .WithName("ListHostedEvents").WithTags("Hosted events").Produces<IReadOnlyList<HostedEventResponse>>(200);
memberV1.MapGet("/me/hosting-venue-options", async (HttpContext c, IHostedEventService s, CancellationToken ct) => Results.Ok(await s.GetVenueOptionsAsync(Member(c), ct)))
    .WithName("ListHostingVenueOptions").WithTags("Hosted events").Produces<IReadOnlyList<HostedVenueOption>>(200);
memberV1.MapGet("/me/hosting-venue-options/{venueId}/overlap", (HttpContext c, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId, IHostedEventService s) =>
    Results.Ok(s.CheckVenueOverlap(Member(c), venueId, startsAt, endsAt, eventId)))
    .WithName("MemberVenueOverlap").WithTags("Member events").Produces<VenueOverlapResponse>(200);
memberV1.MapPost("/me/hosted-events", async (HttpContext c, HostedEventCreateRequest body, IHostedEventService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "create", "new:" + Member(c), body, 201, member => s.CreateAsync(member, body, Idempotency(c), ct), ct); c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/me/hosted-events/{value.EventId}", value);
}).WithName("CreateHostedEvent").WithTags("Hosted events").Produces<HostedEventResponse>(201);
memberV1.MapGet("/me/hosted-events/{eventId}", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
{
    var value = await s.GetAsync(Member(c), eventId, ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value);
}).WithName("GetHostedEvent").WithTags("Hosted events").Produces<HostedEventResponse>(200);
memberV1.MapPut("/me/hosted-events/{eventId}", async (HttpContext c, string eventId, HostedEventUpdateRequest body, IHostedEventService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "update", eventId, body, 200, member => s.UpdateAsync(member, eventId, body, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("UpdateHostedEvent").WithTags("Hosted events").Produces<HostedEventResponse>(200);
memberV1.MapPost("/me/hosted-events/{eventId}/publish", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "publish", eventId, null, 200, member => s.PublishAsync(member, eventId, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("PublishHostedEvent").WithTags("Hosted events").Produces<HostedEventResponse>(200);
memberV1.MapPost("/me/hosted-events/{eventId}/cancel", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
{
    var value = await MemberEventWrite(c, "cancel", eventId, null, 200, member => s.CancelAsync(member, eventId, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct); c.Response.Headers.ETag = value.ETag; return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("CancelHostedEvent").WithTags("Hosted events").Produces<HostedEventResponse>(200);
memberV1.MapPost("/me/hosted-events/{eventId}/invitations", async (HttpContext c, string eventId, HostedEventInvitationRequest body, IHostedEventService s, CancellationToken ct) =>
    Results.Ok(await MemberEventWrite(c, "invite", eventId, body, 200, member => s.InviteAsync(member, eventId, body, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct)))
    .WithMetadata(new IfMatchMetadata()).WithName("InviteToHostedEvent").WithTags("Hosted events").Produces<IReadOnlyList<HostedEventInvitationResponse>>(200);
memberV1.MapGet("/me/hosted-events/{eventId}/dashboard", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) => Results.Ok(await s.DashboardAsync(Member(c), eventId, ct)))
    .WithName("GetHostedEventDashboard").WithTags("Hosted events").Produces<HostedEventDashboardResponse>(200);
memberV1.MapGet("/me/event-invitations/{eventId}", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
{
    var value = await s.GetInvitationAsync(Member(c), eventId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("GetHostedEventInvitation").WithTags("Hosted events").Produces<HostedEventInvitationResponse>(200);
memberV1.MapPost("/me/event-invitations/{eventId}/accept", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
    Results.Ok(await MemberEventWrite(c, "accept", eventId, null, 200, member => s.DecideInvitationAsync(member, eventId, true, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct)))
    .WithMetadata(new IfMatchMetadata()).WithName("AcceptHostedEventInvitation").WithTags("Hosted events").Produces<HostedEventInvitationResponse>(200);
memberV1.MapPost("/me/event-invitations/{eventId}/decline", async (HttpContext c, string eventId, IHostedEventService s, CancellationToken ct) =>
    Results.Ok(await MemberEventWrite(c, "decline", eventId, null, 200, member => s.DecideInvitationAsync(member, eventId, false, c.Request.Headers.IfMatch.FirstOrDefault(), ct), ct)))
    .WithMetadata(new IfMatchMetadata()).WithName("DeclineHostedEventInvitation").WithTags("Hosted events").Produces<HostedEventInvitationResponse>(200);
memberV1.MapPost("/connection-requests", async (HttpContext c, ConnectionRequestCreate body, ICoreService s, CancellationToken ct) => Results.Created("/v1/connection-requests", await s.CreateConnectionRequestAsync(Member(c), body, Idempotency(c), ct)))
    .WithName("CreateConnectionRequest").WithTags("Social").Produces<ConnectionRequestResponse>(201);
memberV1.MapGet("/me/nearby-requests", (HttpContext c, [FromQuery(Name = "request_id")] string[] requestIds,
    ICoreService s, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    return Results.Ok(s.NearbyDecisions(Member(c), requestIds, ct));
}).WithName("GetNearbyDecisions").WithTags("Social").Produces<IReadOnlyList<NearbyDecisionResponse>>(200);
memberV1.MapGet("/connection-requests/{requestId}/nearby-delivery", async (HttpContext c, string requestId,
    [FromQuery(Name = "nearby_id")] string nearbyId, [FromQuery(Name = "peer_id")] string peerId,
    string kind, ICoreService s, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new NearbyDeliveryResponse(await s.CanDeliverNearbyAsync(Member(c), requestId, nearbyId, peerId, kind, ct)));
}).WithName("CheckNearbyDelivery").WithTags("Social").Produces<NearbyDeliveryResponse>(200);
memberV1.MapPatch("/connection-requests/{requestId}", async (HttpContext c, string requestId, ConnectionDecisionRequest body, ICoreService s, CancellationToken ct) => await s.DecideConnectionRequestAsync(Member(c), requestId, body, Idempotency(c), ct) is { } value ? Results.Ok(value) : Results.NoContent())
    .WithName("DecideConnectionRequest").WithTags("Social").Produces<ConnectionResponse>(200).Produces(204);
memberV1.MapGet("/events/{eventId}/commits/quota", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetCommitQuotaAsync(Member(c), eventId, ct)))
    .WithName("GetCommitQuota").WithTags("Commits").Produces<CommitQuotaResponse>(200);
memberV1.MapGet("/events/{eventId}/meeting-spots", async (HttpContext c, string eventId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetMeetingSpotsAsync(Member(c), eventId, ct)))
    .WithName("ListMeetingSpots").WithTags("Commits").Produces<IReadOnlyList<MeetingSpotResponse>>(200);
memberV1.MapGet("/me/commits/incoming", async (HttpContext c, [FromQuery(Name = "event_id")] string? eventId, string? cursor, ICoreService s, CancellationToken ct) =>
{
    var rows = await s.GetIncomingCommitsAsync(Member(c), eventId, ct, cursor);
    c.Response.Headers.CacheControl = "no-store";
    if (rows.Count == IncomingCursor.PageSize) c.Response.Headers["X-Next-Cursor"] = IncomingCursor.Encode(rows[^1]);
    return Results.Ok(rows);
})
    .WithName("ListIncomingCommits").WithTags("Commits").Produces<IReadOnlyList<IncomingCommitResponse>>(200);
memberV1.MapPost("/me/commits/incoming/{requestId}/report", async (HttpContext c, string requestId, CommitReportRequest body, ICoreService s, CancellationToken ct) => Results.Created($"/v1/me/commits/incoming/{requestId}/report", await s.ReportIncomingCommitAsync(Member(c), requestId, body, ct)))
    .WithName("ReportIncomingCommitSender").WithTags("Commits").Produces<MemberReportResponse>(201);
memberV1.MapPost("/me/commits/incoming/{requestId}/block", async (HttpContext c, string requestId, ICoreService s, CancellationToken ct) => { await s.BlockIncomingCommitSenderAsync(Member(c), requestId, ct); return Results.NoContent(); })
    .WithName("BlockIncomingCommitSender").WithTags("Commits").Produces(204);
memberV1.MapGet("/me/commits/outgoing", async (HttpContext c, [FromQuery(Name = "event_id")] string? eventId, string? cursor, ICoreService s, CancellationToken ct) =>
{
    var rows = await s.GetOutgoingCommitsAsync(Member(c), eventId, ct, cursor);
    c.Response.Headers.CacheControl = "no-store";
    if (rows.Count == IncomingCursor.PageSize)
        c.Response.Headers["X-Next-Cursor"] = IncomingCursor.Encode(rows[^1].CreatedAt, rows[^1].RequestId);
    return Results.Ok(rows);
})
    .WithName("ListOutgoingCommits").WithTags("Commits").Produces<IReadOnlyList<OutgoingCommitResponse>>(200);
memberV1.MapGet("/connections", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetConnectionsAsync(Member(c), ct)))
    .WithName("ListConnections").WithTags("Social").Produces<IReadOnlyList<ConnectionResponse>>(200);
memberV1.MapDelete("/connections/{connectionId}", async (HttpContext c, string connectionId, ISocialCapitalService s, CancellationToken ct) =>
    { await s.RemoveConnectionAsync(Member(c), connectionId, ct); return Results.NoContent(); })
    .WithName("RemoveConnection").WithTags("Social capital").Produces(204).Produces<ApiError>(404);
memberV1.MapPost("/members/block", async (HttpContext c, BlockRequest body, ICoreService s, CancellationToken ct) => { await s.BlockAsync(Member(c), body, ct); return Results.NoContent(); })
    .WithName("BlockMember").WithTags("Social").Produces(204);
memberV1.MapDelete("/members/block/{memberId}", async (HttpContext c, string memberId, ICoreService s, CancellationToken ct) => { await s.UnblockAsync(Member(c), memberId, ct); return Results.NoContent(); })
    .WithName("UnblockMember").WithTags("Social").Produces(204);
memberV1.MapGet("/me/blocks", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetBlocksAsync(Member(c), ct)))
    .WithName("ListBlockedMembers").WithTags("Social").Produces<IReadOnlyList<BlockedMemberResponse>>(200);
memberV1.MapGet("/conversations", async (HttpContext c, string? cursor, int? limit, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetConversationsAsync(Member(c), cursor, limit ?? 20, ct)))
    .WithName("ListConversations").WithTags("Chat").Produces<ConversationListResponse>(200);
memberV1.MapGet("/conversations/{conversationId}", async (HttpContext c, string conversationId, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetConversationAsync(Member(c), conversationId, ct)))
    .WithName("GetConversation").WithTags("Chat").Produces<ConversationResponse>(200);
memberV1.MapPost("/conversations/{conversationId}/read", async (HttpContext c, string conversationId, ConversationReadRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.MarkConversationReadAsync(Member(c), conversationId, body, Idempotency(c), ct)))
    .WithName("MarkConversationRead").WithTags("Chat").Produces<ConversationResponse>(200);
memberV1.MapPut("/conversations/{conversationId}/mute", async (HttpContext c, string conversationId, ConversationMuteRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.MuteConversationAsync(Member(c), conversationId, body, ct)))
    .WithName("MuteConversation").WithTags("Chat").Produces<ConversationResponse>(200);
memberV1.MapGet("/conversations/{conversationId}/messages", async (HttpContext c, string conversationId, long? after, int? limit, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetMessagesAsync(Member(c), conversationId, after ?? 0, limit ?? 50, ct)))
    .WithName("ListMessages").WithTags("Chat").Produces<IReadOnlyList<MessageResponse>>(200);
memberV1.MapGet("/conversations/{conversationId}/messages/history", async (HttpContext c, string conversationId, string? cursor, int? limit, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetMessageHistoryAsync(Member(c), conversationId, cursor, limit ?? 50, ct)))
    .WithName("ListMessageHistory").WithTags("Chat").Produces<MessageHistoryResponse>(200);
memberV1.MapPost("/conversations/{conversationId}/messages", async (HttpContext c, string conversationId, MessageCreateRequest body, ICoreService s, CancellationToken ct) => Results.Created($"/v1/conversations/{conversationId}/messages/{body.MessageId}", await s.SendMessageAsync(Member(c), conversationId, body, Idempotency(c), ct)))
    .WithName("SendMessage").WithTags("Chat").Produces<MessageResponse>(201);
memberV1.MapPost("/conversations/{conversationId}/attachments", async (HttpContext c, string conversationId, ICoreService s, CancellationToken ct) =>
{
    if (!c.Request.HasFormContentType) throw new DomainException("ATTACHMENT_MULTIPART_REQUIRED", 415);
    var form = await c.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file") ?? (form.Files.Count == 1 ? form.Files[0] : null)
        ?? throw new DomainException("ATTACHMENT_REQUIRED");
    await using var content = file.OpenReadStream();
    return Results.Created((string?)null, await s.UploadChatAttachmentAsync(Member(c), conversationId, content, file.Length, file.ContentType, file.FileName, Idempotency(c), ct));
})
    .WithMetadata(new RequestSizeLimitAttribute(chatFileOptions.MaxBytes + 512_000))
    .DisableAntiforgery()
    .Accepts<IFormFile>("multipart/form-data")
    .WithName("UploadChatAttachment").WithTags("Chat").Produces<ChatAttachmentUploadResponse>(201).Produces<ApiError>(413).Produces<ApiError>(415);
memberV1.MapGet("/messages/{messageId}/attachment", async (HttpContext c, string messageId, ICoreService s, CancellationToken ct) =>
{
    var value = await s.GetMessageAttachmentAsync(Member(c), messageId, ct);
    c.Response.Headers.CacheControl = "private, max-age=86400";
    c.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.Stream(value.Content, value.MediaType, value.FileName, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue(value.ETag), enableRangeProcessing: true);
})
    .WithName("GetMessageAttachment").WithTags("Chat").Produces<byte[]>(200, contentType: "application/octet-stream").Produces<ApiError>(404).Produces<ApiError>(409);
memberV1.MapPost("/conversations/{conversationId}/typing", async (HttpContext c, string conversationId, ICoreService s, CancellationToken ct) => { await s.StartTypingAsync(Member(c), conversationId, ct); return Results.Accepted(); })
    .WithMetadata(new NoIdempotencyMetadata())
    .WithName("StartTyping").WithTags("Chat").Produces(202);
memberV1.MapPut("/messages/{messageId}/receipt", async (HttpContext c, string messageId, MessageReceiptRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.SaveMessageReceiptAsync(Member(c), messageId, body, Idempotency(c), ct)))
    .WithName("SaveMessageReceipt").WithTags("Chat").Produces<MessageReceiptResponse>(200);
memberV1.MapDelete("/messages/{messageId}", async (HttpContext c, string messageId, ICoreService s, CancellationToken ct) => { await s.DeleteMessageAsync(Member(c), messageId, ct); return Results.NoContent(); })
    .WithName("DeleteMessage").WithTags("Chat").Produces(204);
memberV1.MapPost("/messages/{messageId}/report", async (HttpContext c, string messageId, MessageReportRequest body, ICoreService s, CancellationToken ct) => Results.Created($"/v1/messages/{messageId}/report", await s.ReportMessageAsync(Member(c), messageId, body, ct)))
    .WithName("ReportMessage").WithTags("Chat").Produces<MessageReportResponse>(201);
memberV1.MapPost("/members/{memberId}/report", async (HttpContext c, string memberId, MemberReportRequest body, ICoreService s, CancellationToken ct) => Results.Created($"/v1/members/{memberId}/report", await s.ReportMemberAsync(Member(c), memberId, body, ct)))
    .WithName("ReportMember").WithTags("Social").Produces<MemberReportResponse>(201);
memberV1.MapGet("/me/notification-preferences", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetNotificationPreferencesAsync(Member(c), ct)))
    .WithName("ListNotificationPreferences").WithTags("Preferences and privacy").Produces<IReadOnlyList<NotificationPreferenceResponse>>(200);
memberV1.MapPatch("/me/notification-preferences", async (HttpContext c, NotificationPreferenceRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.SetNotificationPreferenceAsync(Member(c), body, ct)))
    .WithName("SetNotificationPreference").WithTags("Preferences and privacy").Produces<NotificationPreferenceResponse>(200);
memberV1.MapPut("/me/devices/{deviceId}", async (HttpContext c, string deviceId, DeviceRegistrationRequest body, ICoreService s, CancellationToken ct) => Results.Ok(await s.RegisterDeviceAsync(Member(c), deviceId, body, ct)))
    .WithName("RegisterDevice").WithTags("Devices").Produces<DeviceResponse>(200);
memberV1.MapDelete("/me/devices/{deviceId}", async (HttpContext c, string deviceId, ICoreService s, CancellationToken ct) => { await s.RevokeDeviceAsync(Member(c), deviceId, ct); return Results.NoContent(); })
    .WithName("RevokeDevice").WithTags("Devices").Produces(204);
memberV1.MapPost("/me/privacy-requests", async (HttpContext c, PrivacyRequestCreate body, ICoreService s, CancellationToken ct) =>
    Results.Accepted("/v1/me/privacy-requests", await MemberEventWrite(c, "privacy.create", "privacy:" + Member(c), body, 202, async member =>
    {
        if (body is { RequestType: "DELETE", Confirmed: true, Proof: { Provider: "EMAIL" } proof })
        {
            await RequireFreshContactEmailAsync(c, proof, ct);
            await BindVerifiedEntraAsync(c, member, proof.Value, ct);
        }
        VerifiedLogin? socialProof = null;
        if (body is { RequestType: "DELETE", Confirmed: true, Proof: { Provider: "APPLE" or "GOOGLE" } external })
        {
            if (external.Value != external.Provider) throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403);
            socialProof = await c.RequestServices.GetRequiredService<InteractiveAuth>()
                .VerifyOwnerAsync("delete", member, external.Provider, external.VerificationToken, Idempotency(c), ct);
            await c.RequestServices.GetRequiredService<SocialIdentity>().RevokeAppleAsync(socialProof, ct);
        }
        var result = await s.CreatePrivacyRequestAsync(member, body, ct, socialProof);
        if (result is { RequestType: "DELETE", Status: "PROCESSING" } &&
            c.Request.Headers.TryGetValue("X-Deletion-Receipt", out var receipt))
            c.RequestServices.GetRequiredService<DeletionReceiptService>().Record(receipt.ToString(), Idempotency(c));
        return result;
    }, ct)))
    .WithName("CreatePrivacyRequest").WithTags("Preferences and privacy").Produces<PrivacyRequestResponse>(202);
// The original member session is revoked on acceptance. The separate receipt
// authorizes only this yes/no check, even after the worker has erased the account.
v1.MapGet("/auth/deletion-receipt", (HttpContext c, DeletionReceiptService receipts) =>
{
    c.Response.Headers.CacheControl = "no-store";
    return receipts.WasAccepted(c.Request.Headers.Authorization.ToString(), Idempotency(c))
        ? Results.NoContent() : Results.NotFound();
}).AllowAnonymous().RequireRateLimiting("DeletionReceiptCheck").WithName("CheckDeletionReceipt")
    .WithTags("Preferences and privacy").Produces(204).Produces(404).Produces(429);
memberV1.MapGet("/me/privacy-requests", async (HttpContext c, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetPrivacyRequestsAsync(Member(c), ct)))
    .WithName("ListPrivacyRequests").WithTags("Preferences and privacy").Produces<IReadOnlyList<PrivacyRequestResponse>>(200);
memberV1.MapGet("/me/export", async (HttpContext c, ICoreService s, CancellationToken ct) =>
{
    var value = await s.ExportMyDataAsync(Member(c), ct);
    c.Response.Headers.ContentDisposition = $"attachment; filename=\"olga-export-{value.ExportedAt:yyyy-MM-dd}.json\"";
    c.Response.Headers.CacheControl = "no-store";
    return Results.Ok(value);
})
    .WithName("ExportMyData").WithTags("Preferences and privacy").Produces<DataExportResponse>(200);
memberV1.MapGet("/sync/changes", async (HttpContext c, string? cursor, int? limit, ICoreService s, CancellationToken ct) => Results.Ok(await s.GetChangesAsync(Member(c), DecodeCursor(cursor), limit ?? 100, ct)))
    .WithName("GetSyncChanges").WithTags("Offline sync").Produces<SyncResponse>(200);

var adminV1 = app.MapGroup("/v1/admin").RequireAuthorization("AdminAccess");
adminV1.MapGet("/context", async (HttpContext c, IAdminContextService s, IAuthorizationService authorization, CancellationToken ct) =>
{
    var context = await s.ResolveAsync(c.User, ct);
    if ((await authorization.AuthorizeAsync(c.User, "AdminProvisioner")).Succeeded)
    {
        context = context with { Permissions = context.Permissions.Append(AdminProvisioningService.Permission).ToArray() };
        if (inviteAndGrantEnabled && context.IsPlatformAdmin)
            context = context with { Permissions = context.Permissions.Append(AdminProvisioningService.InviteAndGrantPermission).ToArray() };
    }
    return Results.Ok(context);
})
    .WithName("AdminGetContext").WithTags("Admin context").Produces<AdminContextResponse>(200);
if (provisioningOptions is not null)
{
    var provision = adminV1.MapGroup("/provisioning").RequireAuthorization("AdminProvisioner").WithTags("Admin provisioning");
    provision.MapGet("/communities", async (HttpContext c, IAdminContextService s, CancellationToken ct) =>
        Results.Ok((await s.ResolveAsync(c.User, ct)).Communities));
    provision.MapGet("/communities/{communityId}/grants", async (HttpContext c, string communityId, AdminProvisioningService s, CancellationToken ct) =>
        Results.Ok(await s.ListAsync(c.User, communityId, ct)));
    provision.MapDelete("/communities/{communityId}/grants/{principalId}", async (HttpContext c, string communityId, string principalId,
        AdminProvisioningService s, IAdminContextService contexts, IAdminAuditService audit, CancellationToken ct) =>
    {
        var value = await AdminEventWrite(c, communityId, contexts, "COMMUNITY_READ", "administrator.revoke", $"grant:{communityId}:{principalId}", null, 200, async () =>
        {
            var changed = await s.RevokeAsync(c.User, communityId, principalId, c.Request.Headers.IfMatch.ToString(), ct);
            await AuditAdminAsync(c, communityId, "ADMIN_ACCESS_REVOKED", "ADMIN_PRINCIPAL", principalId, contexts, audit, ct);
            return changed;
        }, ct);
        c.Response.Headers.ETag = value.ETag;
        return Results.Ok(value);
    }).WithMetadata(new IfMatchMetadata()).WithName("AdminRevokeCommunityGrant").Produces<AdminCommunityGrantResponse>(200);
    provision.MapPost("/lookup", async (HttpContext c, AdminDirectoryLookupRequest body,
        IAdminContextService context, AdminProvisioningService s, CancellationToken ct) =>
    {
        var actor = await context.ResolveAsync(c.User, ct);
        if (actor.Communities.Count == 0) throw new DomainException("ADMIN_COMMUNITY_REQUIRED", 403);
        c.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await s.LookupAsync(body.WorkEmail, ct));
    });
    provision.MapPost("/grants", async (HttpContext c, AdminCommunityGrantRequest body,
        AdminProvisioningService s, CancellationToken ct) =>
    {
        await s.GrantAsync(c.User, body, c.TraceIdentifier, ct);
        return Results.NoContent();
    });
    if (inviteAndGrantEnabled)
    {
        provision.MapPost("/invite-and-grant", async (HttpContext c, AdminInviteAndGrantRequest body,
            AdminProvisioningService s, CancellationToken ct) =>
            Results.Ok(await s.InviteAndGrantAsync(c.User, body, Idempotency(c), c.TraceIdentifier, ct)))
            .RequireAuthorization("PlatformAdmin").WithName("AdminInviteAndGrantCommunityAccess");
    }
}
adminV1.MapGet("/communities", async (HttpContext c, IAdminContextService s, CancellationToken ct) =>
    Results.Ok((await s.ResolveAsync(c.User, ct)).Communities))
    .WithName("AdminListCommunities").WithTags("Admin context").Produces<IReadOnlyList<AdminCommunityResponse>>(200);
adminV1.MapGet("/communities/{communityId}", async (HttpContext c, string communityId, IAdminContextService s, CancellationToken ct) =>
{
    var context = await s.RequireCommunityAsync(c.User, communityId, ct);
    var value = context.Communities.Single(value => value.CommunityId == communityId);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetCommunity").WithTags("Admin context").Produces<AdminCommunityResponse>(200);

var communityAdminV1 = adminV1.MapGroup("/communities/{communityId}");
communityAdminV1.AddEndpointFilter(async (invocation, next) =>
{
    var communityId = invocation.HttpContext.Request.RouteValues["communityId"]?.ToString()
        ?? throw new DomainException("COMMUNITY_NOT_FOUND", 404);
    await invocation.HttpContext.RequestServices.GetRequiredService<IAdminContextService>()
        .RequireCommunityAsync(invocation.HttpContext.User, communityId, invocation.HttpContext.RequestAborted);
    return await next(invocation);
});
communityAdminV1.MapGet("/stats", async (string communityId, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetStatsAsync(communityId, ct)))
    .WithName("AdminGetStats").WithTags("Admin stats").Produces<AdminStatsResponse>(200);
communityAdminV1.MapGet("/members-page", async (string communityId, string? status, string? search, string? cursor, int? limit, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.PageMembersAsync(communityId, status, search, cursor, limit, ct)))
    .WithName("AdminPageMembers").WithTags("Admin members").Produces<AdminPage<AdminMemberResponse>>(200);
communityAdminV1.MapGet("/members", async (string communityId, string? status, string? search, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetMembersAsync(communityId, status, search, ct)))
    .WithName("AdminListMembers").WithTags("Admin members").Produces<IReadOnlyList<AdminMemberResponse>>(200);
communityAdminV1.MapGet("/members/{memberId}", async (HttpContext c, string communityId, string memberId, IAdminService s, CancellationToken ct) =>
{
    var value = await s.GetMemberAsync(communityId, memberId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetMember").WithTags("Admin members").Produces<AdminMemberResponse>(200);
communityAdminV1.MapPatch("/members/{memberId}", async (HttpContext c, string communityId, string memberId, AdminMemberStatusRequest body, IAdminService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "MEMBER_MANAGE", "member.status", "member:" + memberId, body, 200, async () =>
    {
        var reason = body.ProfileStatus == "HIDDEN" ? RequireWorkflowReason(body.Reason) : null;
        var changed = await s.SetMemberStatusAsync(communityId, memberId, body, c.Request.Headers.IfMatch.ToString(), ct);
        await AuditAdminAsync(c, communityId, "MEMBER_STATUS_CHANGED", "MEMBER", memberId, contextService, audit, ct, reason);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminSetMemberStatus").WithTags("Admin members").Produces<AdminMemberResponse>(200);
communityAdminV1.MapGet("/events-page", async (string communityId, string? status, string? search, string? cursor, int? limit, IAdminEventService s, CancellationToken ct) =>
    Results.Ok(await s.PageEventsAsync(communityId, status, search, cursor, limit, ct)))
    .WithName("AdminPageEvents").WithTags("Admin events").Produces<AdminPage<AdminEventResponse>>(200);
communityAdminV1.MapGet("/events", async (string communityId, string? status, IAdminEventService s, CancellationToken ct) =>
    Results.Ok(await s.GetEventsAsync(communityId, status, ct)))
    .WithName("AdminListEvents").WithTags("Admin events").Produces<IReadOnlyList<AdminEventResponse>>(200);
communityAdminV1.MapGet("/events/{eventId}", async (HttpContext c, string communityId, string eventId, IAdminEventService s, CancellationToken ct) =>
{
    var value = await s.GetEventAsync(communityId, eventId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithName("AdminGetEvent").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapPost("/events", async (HttpContext c, string communityId, AdminEventCreateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "create", "new:" + communityId, body, 201, async () =>
    {
        var changed = await s.CreateEventAsync(communityId, body, Idempotency(c), ct);
        await AuditAdminAsync(c, communityId, "EVENT_CREATED", "EVENT", changed.EventId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/admin/communities/{Uri.EscapeDataString(communityId)}/events/{value.EventId}", value);
}).WithName("AdminCreateEvent").WithTags("Admin events").Produces<AdminEventResponse>(201);
communityAdminV1.MapPut("/events/{eventId}", async (HttpContext c, string communityId, string eventId, AdminEventUpdateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "update", eventId, body, 200, async () =>
    {
        var changed = await s.UpdateEventAsync(communityId, eventId, body, c.Request.Headers[ifMatchHeader].ToString(), ct);
        await AuditAdminAsync(c, communityId, "EVENT_UPDATED", "EVENT", eventId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminUpdateEvent").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapPost("/events/{eventId}/publish", async (HttpContext c, string communityId, string eventId, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "publish", eventId, null, 200, async () =>
    {
        var changed = await s.PublishEventAsync(communityId, eventId, c.Request.Headers[ifMatchHeader].ToString(), ct);
        await AuditAdminAsync(c, communityId, "EVENT_PUBLISHED", "EVENT", eventId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminPublishEvent").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapPost("/events/{eventId}/cancel", async (HttpContext c, string communityId, string eventId, AdminEventCancelRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "cancel", eventId, body, 200, async () =>
    {
        var changed = await s.CancelEventWithReasonAsync(communityId, eventId, body.Reason, c.Request.Headers[ifMatchHeader].ToString(), ct);
        await AuditAdminAsync(c, communityId, "EVENT_CANCELLED", "EVENT", eventId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminCancelEvent").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapPost("/events/{eventId}/reopen", async (HttpContext c, string communityId, string eventId, AdminEventReopenRequest body,
    IAdminEventService s, IAdminContextService contexts, CancellationToken ct) =>
{
    var actor = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    var value = await AdminEventWrite(c, communityId, contexts, "EVENT_MANAGE", "reopen", eventId, body, 200,
        () => s.ReopenEmptyEventAsync(communityId, eventId, body, c.Request.Headers.IfMatch.ToString(), actor.ActorId, c.TraceIdentifier, ct), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminReopenEventAsDraft").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapPut("/events/{eventId}/matching-policy", async (HttpContext c, string communityId, string eventId, AdminEventMatchingPolicyUpdateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "matching-policy", eventId, body, 200, async () =>
    {
        var changed = await s.UpdateMatchingPolicyAsync(communityId, eventId, body, c.Request.Headers[ifMatchHeader].ToString(), ct);
        await AuditAdminAsync(c, communityId, "EVENT_MATCHING_POLICY_CHANGED", "EVENT", eventId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminUpdateEventMatchingPolicy").WithTags("Admin events").Produces<AdminEventResponse>(200);
communityAdminV1.MapGet("/events/{eventId}/attendees", async (string communityId, string eventId, IAdminEventService s, CancellationToken ct) =>
    Results.Ok(await s.GetAttendeesAsync(communityId, eventId, ct)))
    .WithName("AdminListEventAttendees").WithTags("Admin events").Produces<IReadOnlyList<AdminAttendeeResponse>>(200);
communityAdminV1.MapPost("/events/{eventId}/attendees/{memberId}/check-in", async (HttpContext c, string communityId, string eventId, string memberId, IAdminEventService s, IAdminContextService contextService, CancellationToken ct) =>
{
    var context = await contextService.RequireCommunityAsync(c.User, communityId, ct);
    return Results.Ok(await s.CheckInAsync(communityId, eventId, memberId, context.ActorId, c.TraceIdentifier, ct));
})
    .WithName("AdminCheckInEventAttendee").WithTags("Admin events").Produces<RegistrationResponse>(200);
communityAdminV1.MapGet("/events/{eventId}/live-sessions", async (string communityId, string eventId, IAdminEventService s, CancellationToken ct) =>
    Results.Ok(await s.GetLiveSessionsAsync(communityId, eventId, ct)))
    .WithName("AdminListCommunityLiveSessions").WithTags("Admin events").Produces<IReadOnlyList<AdminLiveSessionResponse>>(200);
communityAdminV1.MapGet("/events/{eventId}/report", async (string communityId, string eventId, IAdminEventService s, CancellationToken ct) =>
    Results.Ok(await s.GetReportAsync(communityId, eventId, ct)))
    .WithName("AdminGetCommunityEventReport").WithTags("Admin events").Produces<AdminEventReportResponse>(200).Produces<ApiError>(404);
communityAdminV1.MapGet("/events/{eventId}/check-in-qr", async (HttpContext c, string communityId, string eventId, IAdminEventService s, IOptions<InviteLinkOptions> links, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "no-store";
    var code = await s.GetCommunityCheckInQrAsync(communityId, eventId, ct);
    var payload = InviteLinks.CheckInQrPayload(links.Value, code.EventId, code.Token, code.QrPayload);
    var png = QRCoder.PngByteQRCodeHelper.GetQRCode(payload, QRCoder.QRCodeGenerator.ECCLevel.Q, 8);
    return Results.Ok(new AdminEventCheckInCodeResponse(Convert.ToBase64String(png), code.OpensAt, code.ClosesAt));
}).WithName("AdminGetCommunityCheckInQr").WithTags("Admin events").Produces<AdminEventCheckInCodeResponse>(200);
communityAdminV1.MapGet("/events/{eventId}/report.csv", async (string communityId, string eventId, IAdminEventService s, CancellationToken ct) =>
    Results.File(Encoding.UTF8.GetBytes(EventCheckIn.ToCsv(await s.GetReportAsync(communityId, eventId, ct))), "text/csv; charset=utf-8", $"olga-event-report-{eventId}.csv"))
    .WithName("AdminDownloadCommunityEventReportCsv").WithTags("Admin events").Produces<string>(200, "text/csv").Produces<ApiError>(404);
// These compatibility endpoints read from a fixed community. Apply the same assignment
// check as community-scoped routes before resolving any event or returning its data.
var legacyEventAdminV1 = adminV1.MapGroup("/events/{eventId}");
legacyEventAdminV1.AddEndpointFilter(async (invocation, next) =>
{
    var http = invocation.HttpContext;
    await http.RequestServices.GetRequiredService<IAdminContextService>()
        .RequireCommunityAsync(http.User, AdminEventService.LegacyEventCommunityId, http.RequestAborted);
    return await next(invocation);
});
legacyEventAdminV1.MapGet("/check-in-qr", async (string eventId, IAdminEventService s, IOptions<InviteLinkOptions> links, CancellationToken ct) =>
{
    var code = await s.GetCheckInQrAsync(eventId, ct);
    return Results.Ok(code with { QrPayload = InviteLinks.CheckInQrPayload(links.Value, code.EventId, code.Token, code.QrPayload) });
})
    .WithName("AdminGetEventCheckInQr").WithTags("Admin events").Produces<AdminEventCheckInQrResponse>(200).Produces<ApiError>(404);
legacyEventAdminV1.MapGet("/report", async (string eventId, IAdminEventService s, CancellationToken ct) => Results.Ok(await s.GetReportAsync(eventId, ct)))
    .WithName("AdminGetEventReport").WithTags("Admin events").Produces<AdminEventReportResponse>(200).Produces<ApiError>(404);
legacyEventAdminV1.MapGet("/report.csv", async (string eventId, IAdminEventService s, CancellationToken ct) =>
    Results.File(System.Text.Encoding.UTF8.GetBytes(EventCheckIn.ToCsv(await s.GetReportAsync(eventId, ct))), "text/csv; charset=utf-8", $"olga-event-report-{eventId}.csv"))
    .WithName("AdminDownloadEventReportCsv").WithTags("Admin events").Produces<string>(200, "text/csv").Produces<ApiError>(404);
legacyEventAdminV1.MapGet("/live-sessions", async (string eventId, IAdminEventService s, CancellationToken ct) => Results.Ok(await s.GetLiveSessionsAsync(eventId, ct)))
    .WithName("AdminListLiveSessions").WithTags("Admin events").Produces<IReadOnlyList<AdminLiveSessionResponse>>(200);
communityAdminV1.MapPost("/events/{eventId}/live-sessions/{memberId}/end", async (HttpContext c, string communityId, string eventId, string memberId, string? sessionId, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    await AdminEventWrite(c, communityId, contextService, "EVENT_MANAGE", "live-session.end", eventId, new { memberId, sessionId }, 204, async () =>
    {
        await s.EndLiveSessionAsync(communityId, eventId, memberId, ct, sessionId);
        await AuditAdminAsync(c, communityId, "LIVE_SESSION_ENDED", "EVENT", eventId, contextService, audit, ct);
        return new AdminLiveSessionEndReceipt(true);
    }, ct);
    return Results.NoContent();
}).WithName("AdminEndLiveSession").WithTags("Admin events").Produces(204);
communityAdminV1.MapGet("/venues/{venueId}/overlap", async (HttpContext c, string communityId, string venueId, DateTimeOffset startsAt, DateTimeOffset endsAt, string? eventId, IAdminEventService s, IAdminContextService contexts, CancellationToken ct) =>
{
    var admin = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    if (!admin.Permissions.Contains("VENUE_READ") || !admin.Permissions.Contains("EVENT_MANAGE")) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    return Results.Ok(s.CheckVenueOverlap(communityId, venueId, startsAt, endsAt, eventId));
}).WithName("AdminVenueOverlap").WithTags("Admin venues").Produces<VenueOverlapResponse>(200);
communityAdminV1.MapGet("/venues", async (HttpContext c, string communityId, IAdminEventService s, IAdminContextService contexts, CancellationToken ct) =>
{
    var admin = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    if (!admin.Permissions.Contains("VENUE_READ")) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    return Results.Ok(await s.GetVenuesAsync(communityId, ct));
})
    .WithName("AdminListVenues").WithTags("Admin venues").Produces<IReadOnlyList<AdminVenueResponse>>(200);
communityAdminV1.MapPost("/venues", async (HttpContext c, string communityId, AdminVenueCreateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var admin = await contextService.RequireCommunityAsync(c.User, communityId, ct);
    if (!admin.Permissions.Contains("VENUE_MANAGE")) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    if (body.Availability == "PLATFORM" && !admin.IsPlatformAdmin) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    var value = await s.CreateVenueAsync(communityId, body, Idempotency(c), ct);
    await AuditAdminAsync(c, communityId, "VENUE_CREATED", "VENUE", value.VenueId, contextService, audit, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/admin/communities/{Uri.EscapeDataString(communityId)}/venues/{value.VenueId}", value);
}).WithName("AdminCreateVenue").WithTags("Admin venues").Produces<AdminVenueResponse>(201);
communityAdminV1.MapPut("/venues/{venueId}", async (HttpContext c, string communityId, string venueId, AdminVenueUpdateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var admin = await contextService.RequireCommunityAsync(c.User, communityId, ct);
    if (body.Availability is not null && !admin.IsPlatformAdmin) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    var value = await AdminEventWrite(c, communityId, contextService, "VENUE_MANAGE", "venue.update", venueId, body, 200, async () =>
    {
        var changed = await s.UpdateVenueAsync(communityId, venueId, body, c.Request.Headers.IfMatch.ToString(), ct);
        await AuditAdminAsync(c, communityId, "VENUE_UPDATED", "VENUE", venueId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminUpdateVenue").WithTags("Admin venues").Produces<AdminVenueResponse>(200);
communityAdminV1.MapGet("/venue-packages", async (string communityId, string? venueId, IAdminEventService s, CancellationToken ct) => Results.Ok(await s.GetVenuePackagesAsync(communityId, venueId, ct)))
    .WithName("AdminListVenuePackages").WithTags("Admin venues").Produces<IReadOnlyList<VenuePackageResponse>>(200);
communityAdminV1.MapGet("/venue-packages/{venuePackageId}", async (HttpContext c, string communityId, string venuePackageId, IAdminEventService s, CancellationToken ct) =>
{
    var value = await s.GetVenuePackageAsync(communityId, venuePackageId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetVenuePackage").WithTags("Admin venues").Produces<VenuePackageResponse>(200);
communityAdminV1.MapPost("/venue-packages", async (HttpContext c, string communityId, AdminVenuePackageCreateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "VENUE_MANAGE", "package.create", "packages:" + communityId, body, 201, async () =>
    {
        var changed = await s.CreateVenuePackageAsync(communityId, body, Idempotency(c), ct);
        await AuditAdminAsync(c, communityId, "VENUE_PACKAGE_CREATED", "VENUE_PACKAGE", changed.VenuePackageId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/admin/communities/{Uri.EscapeDataString(communityId)}/venue-packages/{value.VenuePackageId}", value);
}).WithName("AdminCreateVenuePackage").WithTags("Admin venues").Produces<VenuePackageResponse>(201);
communityAdminV1.MapPut("/venue-packages/{venuePackageId}", async (HttpContext c, string communityId, string venuePackageId, AdminVenuePackageUpdateRequest body, IAdminEventService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "VENUE_MANAGE", "package.update", venuePackageId, body, 200, async () =>
    {
        var changed = await s.UpdateVenuePackageAsync(communityId, venuePackageId, body, c.Request.Headers.IfMatch.FirstOrDefault(), ct);
        await AuditAdminAsync(c, communityId, "VENUE_PACKAGE_UPDATED", "VENUE_PACKAGE", venuePackageId, contextService, audit, ct);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminUpdateVenuePackage").WithTags("Admin venues").Produces<VenuePackageResponse>(200);
communityAdminV1.MapGet("/reports-page", async (string communityId, string? queue, string? cursor, int? limit, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.PageReportsAsync(communityId, queue, cursor, limit, ct)))
    .WithName("AdminPageReports").WithTags("Admin moderation").Produces<AdminPage<AdminReportResponse>>(200);
communityAdminV1.MapGet("/reports", async (string communityId, string? status, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetReportsAsync(communityId, status, ct)))
    .WithName("AdminListReports").WithTags("Admin moderation").Produces<IReadOnlyList<AdminReportResponse>>(200);
communityAdminV1.MapGet("/reports/{reportId}", async (HttpContext c, string communityId, string reportId, IAdminService s, CancellationToken ct) =>
{
    var value = await s.GetReportAsync(communityId, reportId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetModerationReport").WithTags("Admin moderation").Produces<AdminReportResponse>(200);
communityAdminV1.MapPost("/reports/{reportId}/workflow", async (HttpContext c, string communityId, string reportId,
    AdminReportWorkflowRequest body, IAdminService s, IAdminContextService contexts, IAdminAuditService audit, CancellationToken ct) =>
{
    var actor = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    var value = await AdminEventWrite(c, communityId, contexts, "MODERATION_MANAGE", "report.workflow", "report:" + reportId, body, 200, async () =>
    {
        var reason = body.Action is "ESCALATE" or "TAKE_ESCALATED" ? RequireWorkflowReason(body.Reason) : null;
        var changed = await s.UpdateReportWorkflowAsync(communityId, reportId, actor.ActorId, body, c.Request.Headers.IfMatch.ToString(), ct);
        var action = body.Action switch
        {
            "ESCALATE" => "MODERATION_CASE_ESCALATED",
            "RELEASE" => "MODERATION_CASE_UNASSIGNED",
            _ => "MODERATION_CASE_ASSIGNED"
        };
        await AuditAdminAsync(c, communityId, action, "MODERATION_CASE", reportId, contexts, audit, ct, reason);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminUpdateModerationWorkflow").WithTags("Admin moderation").Produces<AdminReportResponse>(200);
communityAdminV1.MapPatch("/reports/{reportId}", async (HttpContext c, string communityId, string reportId, AdminStatusRequest body, IAdminService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "MODERATION_MANAGE", "report.status", "report:" + reportId, body, 200, async () =>
    {
        var actor = await contextService.RequireCommunityAsync(c.User, communityId, ct);
        var current = await s.GetReportAsync(communityId, reportId, ct);
        if (current.AssignedAdminPrincipalId is not null && current.AssignedAdminPrincipalId != actor.ActorId)
            throw new DomainException("REPORT_ASSIGNED_TO_ANOTHER_ADMIN", 409);
        var reason = body.Status is "ACTIONED" or "CLOSED" ? RequireWorkflowReason(body.Reason) : null;
        var changed = await s.SetReportStatusAsync(communityId, reportId, body, c.Request.Headers.IfMatch.ToString(), ct);
        await AuditAdminAsync(c, communityId, "MODERATION_STATUS_CHANGED", "MODERATION_CASE", reportId, contextService, audit, ct, reason);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminSetReportStatus").WithTags("Admin moderation").Produces<AdminReportResponse>(200);
communityAdminV1.MapGet("/privacy-requests-page", async (string communityId, string? queue, string? cursor, int? limit, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.PagePrivacyAsync(communityId, queue, cursor, limit, ct)))
    .WithName("AdminPagePrivacyRequests").WithTags("Admin privacy").Produces<AdminPage<AdminPrivacyRequestResponse>>(200);
communityAdminV1.MapGet("/privacy-requests", async (string communityId, string? status, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetPrivacyRequestsAsync(communityId, status, ct)))
    .WithName("AdminListPrivacyRequests").WithTags("Admin privacy").Produces<IReadOnlyList<AdminPrivacyRequestResponse>>(200);
communityAdminV1.MapGet("/privacy-requests/{privacyRequestId}", async (HttpContext c, string communityId, string privacyRequestId, IAdminService s, CancellationToken ct) =>
{
    var value = await s.GetPrivacyRequestAsync(communityId, privacyRequestId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetPrivacyRequest").WithTags("Admin privacy").Produces<AdminPrivacyRequestResponse>(200);
communityAdminV1.MapPatch("/privacy-requests/{privacyRequestId}", async (HttpContext c, string communityId, string privacyRequestId, AdminStatusRequest body, IAdminService s, IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contextService, "PRIVACY_MANAGE", "privacy.status", "privacy:" + privacyRequestId, body, 200, async () =>
    {
        var reason = body.Status is "REJECTED" or "COMPLETED" ? RequireWorkflowReason(body.Reason) : null;
        var changed = await s.SetPrivacyRequestStatusAsync(communityId, privacyRequestId, body, c.Request.Headers.IfMatch.ToString(), ct);
        await AuditAdminAsync(c, communityId, "PRIVACY_STATUS_CHANGED", "PRIVACY_REQUEST", privacyRequestId, contextService, audit, ct, reason);
        return changed;
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
})
    .WithMetadata(new IfMatchMetadata()).WithName("AdminSetPrivacyRequestStatus").WithTags("Admin privacy").Produces<AdminPrivacyRequestResponse>(200);
communityAdminV1.MapGet("/audit-events-page", async (string communityId, string? actor, string? action, string? resource,
    DateOnly? from, DateOnly? to, string? cursor, int? limit, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.PageAuditAsync(communityId, actor, action, resource, from, to, cursor, limit, ct)))
    .WithName("AdminPageAuditEvents").WithTags("Admin audit").Produces<AdminPage<AdminAuditEventResponse>>(200);
communityAdminV1.MapGet("/audit-events", async (string communityId, string? resourceType, string? resourceId, IAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetAuditEventsAsync(communityId, ct, resourceType, resourceId)))
    .WithName("AdminListAuditEvents").WithTags("Admin audit").Produces<IReadOnlyList<AdminAuditEventResponse>>(200);

var eventStaffV1 = app.MapGroup("/v1/admin/event-staff/events").RequireAuthorization("EventStaff").WithTags("Event staff");
eventStaffV1.MapGet("/{eventId}/summary", async (HttpContext c, string eventId, IAdminContextService access, IAdminEventService events, CancellationToken ct) =>
{
    var assignment = access.RequireEventStaff(c.User, eventId, AdminContextService.EventReportRead, ct);
    return Results.Ok(await events.GetEventStaffSummaryAsync(assignment.CommunityId, eventId, ct));
}).WithName("EventStaffGetSummary").Produces<EventStaffSummaryResponse>(200);
eventStaffV1.MapPost("/{eventId}/attendees/{memberId}/check-in", async (HttpContext c, string eventId, string memberId, IAdminContextService access, IAdminEventService events, CancellationToken ct) =>
{
    var assignment = access.RequireEventStaff(c.User, eventId, AdminContextService.EventCheckIn, ct);
    await events.CheckInAsync(assignment.CommunityId, eventId, memberId, assignment.ActorId, c.TraceIdentifier, ct);
    return Results.NoContent();
}).WithName("EventStaffCheckInAttendee").Produces(204);

communityAdminV1.MapGet("/venues/{venueId}/image-status", (HttpContext c, string communityId, string venueId, VenueImageService images) =>
{
    c.Response.Headers.CacheControl = "no-store";
    var value = images.ReadStatus(communityId, venueId);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetVenueImageStatus").WithTags("Admin venues").Produces<VenueImageStatus>(200);
communityAdminV1.MapGet("/venues/{venueId}/image", async (HttpContext c, string communityId, string venueId, VenueImageService images, CancellationToken ct) =>
{
    c.Response.Headers.CacheControl = "private, no-store";
    c.Response.Headers["X-Content-Type-Options"] = "nosniff";
    return Results.Stream(await images.ReadApprovedAsync(communityId, venueId, ct), "image/webp");
}).WithName("AdminGetApprovedVenueImage").WithTags("Admin venues").Produces<byte[]>(200, contentType: "image/webp");
communityAdminV1.MapPut("/venues/{venueId}/image", async (HttpContext c, string communityId, string venueId, VenueImageService images,
    IAdminContextService contexts, CancellationToken ct) =>
{
    var actor = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    if (!actor.Permissions.Contains("VENUE_MANAGE")) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    if (!c.Request.HasFormContentType) throw new DomainException("VENUE_IMAGE_MULTIPART_REQUIRED", 415);
    var form = await c.Request.ReadFormAsync(ct);
    var file = form.Files.Count == 1 ? form.Files.GetFile("file") : null;
    if (file is null) throw new DomainException("VENUE_IMAGE_REQUIRED");
    if (file.Length is <= 0 or > VenueImageService.MaximumBytes) throw new DomainException("VENUE_IMAGE_SIZE_INVALID", 413);
    var bytes = new byte[(int)file.Length];
    await using var content = file.OpenReadStream();
    await content.ReadExactlyAsync(bytes, ct);
    var value = await images.UploadAsync(communityId, venueId, bytes, file.ContentType, Idempotency(c),
        c.Request.Headers.IfMatch.ToString(), actor.ActorId, c.TraceIdentifier, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Accepted(value: value);
}).WithMetadata(new IfMatchMetadata(), new RequestSizeLimitAttribute(5_500_000)).DisableAntiforgery()
    .Accepts<IFormFile>("multipart/form-data").WithName("AdminUploadVenueImage").WithTags("Admin venues").Produces<VenueImageStatus>(202);
communityAdminV1.MapDelete("/venues/{venueId}/image", async (HttpContext c, string communityId, string venueId, VenueImageService images,
    IAdminContextService contexts, CancellationToken ct) =>
{
    var actor = await contexts.RequireCommunityAsync(c.User, communityId, ct);
    var value = await AdminEventWrite(c, communityId, contexts, "VENUE_MANAGE", "venue.image.remove", venueId, null, 200,
        () => images.RemoveAsync(communityId, venueId, c.Request.Headers.IfMatch.ToString(), actor.ActorId, c.TraceIdentifier, ct), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminRemoveVenueImage").WithTags("Admin venues").Produces<VenueImageStatus>(200);

var platformAdminV1 = app.MapGroup("/v1/platform-admin").RequireAuthorization("PlatformAdmin");
platformAdminV1.MapGet("/errors", async (HttpContext context, ErrorMonitorService monitor,
    int? minutes, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(await monitor.ReadAsync(context.User, minutes, from, to, ct));
}).WithName("PlatformErrorMonitor").WithTags("Platform operations").Produces<ErrorSnapshot>();
platformAdminV1.MapPut("/communities/{communityId}", async (HttpContext c, string communityId, AdminCommunityUpdateRequest body,
    CommunityAdminService service, IAdminContextService contexts, IAdminAuditService audit, CancellationToken ct) =>
{
    var value = await AdminEventWrite(c, communityId, contexts, "COMMUNITY_READ", "community.update", "community:" + communityId, body, 200, async () =>
    {
        var row = await service.UpdateAsync(c.User, communityId, body, c.Request.Headers.IfMatch.ToString(), ct);
        await AuditAdminAsync(c, communityId, "COMMUNITY_UPDATED", "COMMUNITY", communityId, contexts, audit, ct);
        return new AdminCommunityResponse(row.CommunityId, row.Name, row.Status, row.DefaultLocale, FormattableString.Invariant($"\"{row.RowVersion}\""));
    }, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("PlatformAdminUpdateCommunity").WithTags("Admin communities").Produces<AdminCommunityResponse>(200);
platformAdminV1.MapPost("/communities", async (HttpContext c, AdminCommunityCreateRequest body,
    CommunityAdminService service, CancellationToken ct) =>
{
    var community = await service.CreateAsync(c.User, body, Idempotency(c), c.TraceIdentifier, ct);
    c.Response.Headers.ETag = FormattableString.Invariant($"\"{community.RowVersion}\"");
    var value = new AdminCommunityResponse(community.CommunityId, community.Name, community.Status, community.DefaultLocale);
    return Results.Created($"/v1/admin/communities/{community.CommunityId}", value);
}).WithName("PlatformAdminCreateCommunity").WithTags("Admin communities").Produces<AdminCommunityResponse>(201);
var sciAdminV1 = platformAdminV1.MapGroup("/sci");
sciAdminV1.MapGet("/overview", async (HttpContext c, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
    Results.Ok(await s.GetOverviewAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), ct)))
    .WithName("AdminGetSciOverview").WithTags("Admin SCI").Produces<SciAdminOverviewResponse>(200);
sciAdminV1.MapGet("/configuration", async (HttpContext c, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
{
    var value = await s.GetConfigurationAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetSciConfiguration").WithTags("Admin SCI").Produces<SciAdminConfigurationResponse>(200);
sciAdminV1.MapGet("/approvals", async (HttpContext c, string? status, string? cursor, int? limit, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
    Results.Ok(await s.ListApprovalsAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), status, cursor, limit ?? 50, ct)))
    .WithName("AdminListSciApprovals").WithTags("Admin SCI").Produces<SciAdminChangeApprovalPage>(200);
sciAdminV1.MapGet("/approvals/{approvalId}", async (HttpContext c, string approvalId, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
{
    var value = await s.GetApprovalAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), approvalId, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithName("AdminGetSciApproval").WithTags("Admin SCI").Produces<SciAdminChangeApprovalResponse>(200);
sciAdminV1.MapPost("/approvals", async (HttpContext c, SciAdminChangeProposalRequest body, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
{
    var value = await s.CreateApprovalAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), body, ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Created($"/v1/platform-admin/sci/approvals/{value.ChangeApprovalId}", value);
}).WithName("AdminCreateSciApproval").WithTags("Admin SCI").Produces<SciAdminChangeApprovalResponse>(201);
sciAdminV1.MapPost("/approvals/{approvalId}/decision", async (HttpContext c, string approvalId, SciAdminChangeDecisionRequest body, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
{
    var value = await s.DecideApprovalAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), approvalId, body.Approve, c.Request.Headers[ifMatchHeader].ToString(), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminDecideSciApproval").WithTags("Admin SCI").Produces<SciAdminChangeApprovalResponse>(200);
sciAdminV1.MapPost("/approvals/{approvalId}/apply", async (HttpContext c, string approvalId, IAdminContextService contextService, ISciAdminService s, CancellationToken ct) =>
{
    var value = await s.ApplyApprovalAsync(AdminActor(await contextService.ResolveAsync(c.User, ct)), approvalId, c.Request.Headers[ifMatchHeader].ToString(), ct);
    c.Response.Headers.ETag = value.ETag;
    return Results.Ok(value);
}).WithMetadata(new IfMatchMetadata()).WithName("AdminApplySciApproval").WithTags("Admin SCI").Produces<SciAdminChangeApprovalResponse>(200);
if (local) await LocalDevelopmentSeeder.SeedAsync(app.Services, CancellationToken.None);
app.Run();

static async Task RequireVerifiedEmailAsync(HttpContext context, string? email)
{
    if (string.IsNullOrWhiteSpace(email)) throw new DomainException("EMAIL_VERIFICATION_REQUIRED", 403);
    var result = await context.AuthenticateAsync("MemberEmailProof");
    var principal = result.Principal;
    var matches = principal is not null && principal.FindAll("email").Concat(principal.FindAll("emails"))
        .Any(claim => string.Equals(claim.Value.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase));
    if (!result.Succeeded || !matches || string.Equals(result.Principal?.FindFirst("email_verified")?.Value, "false", StringComparison.OrdinalIgnoreCase))
        throw new DomainException("EMAIL_VERIFICATION_REQUIRED", 403);
    context.Items["VerifiedEntraIdentity"] = principal!.Identity;
}

static async Task RequireFreshContactEmailAsync(HttpContext context, MemberContactProof proof, CancellationToken ct)
{
    if (string.IsNullOrWhiteSpace(proof.Value) || string.IsNullOrWhiteSpace(proof.VerificationToken))
        throw new DomainException("CONTACT_VERIFICATION_REQUIRED", 403);
    var options = context.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("MemberEmailProof");
    if (options.ConfigurationManager is null) throw new DomainException("EMAIL_VERIFICATION_REQUIRED", 403);
    var metadata = await options.ConfigurationManager.GetConfigurationAsync(ct);
    var parameters = options.TokenValidationParameters.Clone();
    parameters.IssuerSigningKeys = metadata.SigningKeys;
    var result = await new JsonWebTokenHandler().ValidateTokenAsync(proof.VerificationToken, parameters);
    if (!result.IsValid || result.ClaimsIdentity is null) throw new DomainException("EMAIL_VERIFICATION_REQUIRED", 403);
    var identity = result.ClaimsIdentity;
    var matches = identity.FindAll("email").Concat(identity.FindAll("emails"))
        .Any(claim => string.Equals(claim.Value.Trim(), proof.Value.Trim(), StringComparison.OrdinalIgnoreCase));
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var authTime = identity.FindFirst("auth_time")?.Value;
    if (!matches || string.Equals(identity.FindFirst("email_verified")?.Value, "false", StringComparison.OrdinalIgnoreCase) ||
        !long.TryParse(identity.FindFirst("iat")?.Value, out var issuedAt) || issuedAt < now - 600 || issuedAt > now + 120 ||
        (authTime is not null && (!long.TryParse(authTime, out var authenticatedAt) || authenticatedAt < now - 600 || authenticatedAt > now + 120)))
        throw new DomainException("EMAIL_VERIFICATION_REQUIRED", 403);
    context.Items["VerifiedEntraIdentity"] = identity;
}

static async Task BindVerifiedEntraAsync(HttpContext context, string memberId, string email, CancellationToken ct)
{
    if (context.RequestServices.GetService<NpgsqlDataSource>() is null) return; // In-memory development host.
    var identity = context.Items["VerifiedEntraIdentity"] as System.Security.Claims.ClaimsIdentity;
    if (!Guid.TryParse(identity?.FindFirst("tid")?.Value, out var tenant) ||
        !Guid.TryParse(identity?.FindFirst("oid")?.Value, out var objectId))
        throw new DomainException("ENTRA_IDENTITY_REQUIRED", 403);
    await context.RequestServices.GetRequiredService<MemberEntraIdentityService>()
        .BindAsync(memberId, email, tenant, objectId, ct);
}

static bool HasScope(System.Security.Claims.ClaimsPrincipal user, string requiredScope) =>
    !string.IsNullOrWhiteSpace(requiredScope) && user.FindAll("scp")
        .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .Contains(requiredScope, StringComparer.Ordinal);

static string RequireWorkflowReason(string? reason)
{
    var value = reason?.Trim();
    return value is { Length: > 0 and <= 500 } ? value : throw new DomainException("ADMIN_REASON_REQUIRED");
}

static async Task AuditAdminAsync(HttpContext httpContext, string communityId, string action, string resourceType, string resourceId,
    IAdminContextService contextService, IAdminAuditService audit, CancellationToken ct, string? reason = null)
{
    var context = await contextService.ResolveAsync(httpContext.User, ct);
    await audit.AppendAsync(context.ActorId, communityId, action, resourceType, resourceId, httpContext.TraceIdentifier, ct, reason: reason);
}

// Caller identity always comes from the validated application session.
static string? OptionalMember(HttpContext context) => context.User.Identity?.AuthenticationType == MemberSessionHandler.SchemeName
    ? context.User.FindFirst("member_id")?.Value : null;
static string Member(HttpContext context) => OptionalMember(context) ?? throw new DomainException("MEMBER_AUTHENTICATION_REQUIRED", 401);

// POST /v1/conversations/{id}/attachments carries a file, so it gets the chat file limit instead of the JSON one.
static bool IsChatAttachmentUpload(PathString path) =>
    path.StartsWithSegments("/v1/conversations", out var rest) && rest.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, "attachments"];

// POST /v1/conversations/{id}/typing: an ephemeral realtime signal.
static bool IsTypingSignal(PathString path) =>
    path.StartsWithSegments("/v1/conversations", out var rest) && rest.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, "typing"];

// POST /v1/invitations/{token}/open: only flips APPROVED to OPENED once, so a replay is harmless.
static bool IsInvitationOpen(PathString path) =>
    path.StartsWithSegments("/v1/invitations", out var rest) && rest.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, "open"];

string Idempotency(HttpContext context) => context.Request.Headers[idempotencyKeyHeader].ToString();

Task<T> MemberEventWrite<T>(HttpContext context, string operation, string resource, object? body,
    short status, Func<string, Task<T>> execute, CancellationToken ct) where T : class
{
    var member = Member(context);
    return context.RequestServices.GetRequiredService<EventCommandReplay>().ExecuteAsync(
        "event.command.member." + operation, member, Idempotency(context), resource,
        new { body, version = context.Request.Headers.IfMatch.ToString() }, status, () => execute(member), ct);
}

async Task<T> AdminEventWrite<T>(HttpContext http, string communityId, IAdminContextService contexts,
    string permission, string operation, string resource, object? body, short status, Func<Task<T>> execute, CancellationToken ct) where T : class
{
    var admin = await contexts.RequireCommunityAsync(http.User, communityId, ct);
    if (!admin.Permissions.Contains(permission)) throw new DomainException("ADMIN_PERMISSION_REQUIRED", 403);
    return await http.RequestServices.GetRequiredService<EventCommandReplay>().ExecuteAsync(
        "event.command.admin." + operation, admin.ActorId, Idempotency(http), resource,
        new { communityId, body, version = http.Request.Headers.IfMatch.ToString() }, status, execute, ct);
}

static Guid ProvisioningId(IConfiguration configuration, string key) =>
    Guid.TryParse(configuration[$"AdminProvisioning:{key}"], out var value) && value != Guid.Empty
        ? value
        : throw new InvalidOperationException($"AdminProvisioning:{key} must contain a valid ID.");

static Uri ProvisioningInviteRedirect(IConfiguration configuration) =>
    Uri.TryCreate(configuration["AdminProvisioning:InviteRedirectUrl"], UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo)
        ? uri
        : throw new InvalidOperationException("AdminProvisioning:InviteRedirectUrl must contain an HTTPS portal URL.");

static SciAdminActor AdminActor(AdminContextResponse context) =>
    new(context.ActorId, context.Roles.ToHashSet(StringComparer.Ordinal));

static void AddHeaderParameter(OpenApiOperation operation, string name, bool required, string description, int? maxLength = null)
{
    operation.Parameters ??= [];
    if (operation.Parameters.Any(parameter =>
            parameter.In == ParameterLocation.Header
            && string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))) return;

    operation.Parameters.Add(new OpenApiParameter
    {
        Name = name,
        In = ParameterLocation.Header,
        Required = required,
        Description = description,
        Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = maxLength }
    });
}

static long DecodeCursor(string? cursor)
{
    if (string.IsNullOrWhiteSpace(cursor)) return 0;
    try
    {
        var value = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
        return long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var sequence) && sequence >= 0
            ? sequence
            : throw new FormatException();
    }
    catch (FormatException) { throw new DomainException("SYNC_CURSOR_INVALID"); }
}

static async Task Error(HttpContext context, int status, string code, Exception? exception = null, bool includeStackTrace = false, object? details = null)
{
    if (status == 503 && !context.Response.HasStarted)
    {
        if (!context.Request.Path.StartsWithSegments("/v1/auth/phone"))
            context.Response.Headers["Retry-After"] = "2";
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Availability")
            .LogWarning("Service unavailable {Method} {Route} {Code} {TraceId}", context.Request.Method, route, code, context.TraceIdentifier);
    }
    if (context.Response.HasStarted) return;
    if (context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "CreatePrivacyRequest")
        context.Items["PrivacyErrorCode"] = code;
    context.Response.StatusCode = status; context.Response.ContentType = "application/problem+json";
    var message = exception?.GetBaseException().Message ?? code switch
    {
        "IDEMPOTENCY_KEY_REQUIRED" => "An Idempotency-Key header is required for every mutation.",
        "IF_MATCH_REQUIRED" => "An If-Match header is required.",
        "MEMBER_NOT_REGISTERED" => "The member must be registered by the identity service before profile onboarding.",
        "MEMBER_IDENTITY_ALREADY_REGISTERED" => "This email or phone number already belongs to a member; sign in instead.",
        "MEMBER_IDENTITY_ALREADY_LINKED" => "The email and mobile number do not match the registered account. Please use your registered details.",
        "CONTACT_ACCOUNT_MISMATCH" => "The contact you verified does not belong to this account.",
        "CONTACT_VERIFICATION_REQUIRED" => "Verify your registered contact and the contact you want to save.",
        "MEMBER_IDENTITY_REVOKED" => "This email or phone number has been revoked and can't be used to sign in.",
        "PHONE_VERIFICATION_BLOCKED" => "We can't send a code to this number right now. Please try again later.",
        "PHONE_VERIFICATION_RATE_LIMITED" => "Too many verification requests. Please wait before trying again.",
        "PHONE_VERIFICATION_RECIPIENT_NOT_ALLOWED" => "This phone number cannot receive a verification code in the current environment.",
        "PHONE_VERIFICATION_CONFIGURATION_ERROR" or "PHONE_VERIFICATION_UNAVAILABLE" => "Phone verification is temporarily unavailable.",
        "RESOURCE_REFERENCE_NOT_FOUND" => "A referenced resource does not exist.",
        "RESOURCE_VERSION_CONFLICT" => "The resource changed since it was read.",
        "INTERNAL_ERROR" => "The request could not be completed.",
        _ => "The request is invalid or cannot be completed in its current state."
    };
    await context.Response.WriteAsJsonAsync(new ApiError(code, message, context.TraceIdentifier, StackTrace: includeStackTrace ? exception?.ToString() : null, Details: details));
}

static byte[] ReadIdentityMasterKey(IConfiguration configuration)
{
    var encoded = configuration["IdentityProtection:MasterKeyBase64"];
    try
    {
        var key = Convert.FromBase64String(encoded ?? "");
        if (key.Length == 32) return key;
    }
    catch (FormatException) { }
    throw new InvalidOperationException("IdentityProtection__MasterKeyBase64 must contain a Base64-encoded 32-byte key.");
}

static bool IsTwilioSid(string value, string prefix) =>
    value.Length == 34
    && value.StartsWith(prefix, StringComparison.Ordinal)
    && value[2..].All(Uri.IsHexDigit);

public partial class Program { }
internal sealed class MemberContextMetadata { }
internal sealed class RequiredMemberContextMetadata { }
internal sealed class OptionalMemberContextMetadata { }
internal sealed class IfMatchMetadata { }
// A replay-safe POST that intentionally does not require an Idempotency-Key.
internal sealed class NoIdempotencyMetadata { }
