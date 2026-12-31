using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Security.Artifacts;
using RadPlan.Security.Authorization;
using RadPlan.Security.Certificates;
using RadPlan.Security.Encryption;
using RadPlan.Security.Identity;
using RadPlan.Security.Secrets;

namespace RadPlan.Security.Authentication;

/// <summary>
/// Registers OIDC/JWT bearer authentication, JIT user provisioning, default authenticated
/// fallback policy and problem-details challenge responses (including <c>session_expired</c>).
/// Health, version and capability bootstrap endpoints opt out with <c>AllowAnonymous</c>.
/// </summary>
public static class RadPlanAuthenticationExtensions
{
    public static IServiceCollection AddRadPlanSecurity(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<RadPlanAuthenticationOptions>()
            .Bind(configuration.GetSection(RadPlanAuthenticationOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<RadPlanAuthenticationOptions>, RadPlanAuthenticationOptionsValidator>());
        services.AddSingleton(environment);
        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IUserProvisioner, UserProvisioner>();
        services.TryAddSingleton<ICurrentUser, HttpContextCurrentUser>();
        services.TryAddSingleton<IClinicalAuthorization, ClinicalAuthorization>();

        // Secrets, field encryption, certificate checks and short-lived artifact access (T1.3.5).
        services.AddOptions<SecretResolverOptions>()
            .Bind(configuration.GetSection(SecretResolverOptions.SectionName));
        services.TryAddSingleton<ISecretResolver, SecretResolver>();
        services.AddOptions<FieldEncryptionOptions>()
            .Bind(configuration.GetSection(FieldEncryptionOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<FieldEncryptionOptions>, FieldEncryptionOptionsValidator>());
        services.TryAddSingleton<IFieldEncryption, FieldEncryptionService>();
        services.AddOptions<CertificateOptions>()
            .Bind(configuration.GetSection(CertificateOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<CertificateOptions>, CertificateOptionsValidator>());
        services.TryAddSingleton<ICertificateService, CertificateService>();
        services.AddOptions<ArtifactAccessOptions>()
            .Bind(configuration.GetSection(ArtifactAccessOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ArtifactAccessOptions>, ArtifactAccessOptionsValidator>());
        services.TryAddSingleton<IArtifactAccessTokenService, ArtifactAccessTokenService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<RadPlanAuthenticationOptions>>((jwt, authOptions) =>
            {
                var options = authOptions.Value;
                jwt.MapInboundClaims = false;
                jwt.IncludeErrorDetails = false;
                if (options.IsOidcMode)
                {
                    // Production path: discover signing keys and issuer from the OIDC authority.
                    jwt.Authority = options.Authority;
                    jwt.RequireHttpsMetadata = options.RequireHttpsMetadata;
                }

                jwt.TokenValidationParameters = BuildValidationParameters(options);
                jwt.Events = CreateEvents();
            });

        services.AddAuthorization(options =>
        {
            // Secure by default: every endpoint requires an authenticated user unless it explicitly
            // opts out (health probes, version, capability read model, OpenAPI document).
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });

        return services;
    }

    private static TokenValidationParameters BuildValidationParameters(RadPlanAuthenticationOptions options)
    {
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(options.ClockSkewSeconds),
            NameClaimType = "name",
            RoleClaimType = options.RoleClaimType,
            ValidAudience = options.Audience,
        };

        if (options.IsDevelopmentMode)
        {
            parameters.ValidIssuer = options.DevelopmentIssuer;
            parameters.IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey!));
            parameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
        }

        return parameters;
    }

    private static JwtBearerEvents CreateEvents() => new()
    {
        OnTokenValidated = async context =>
        {
            var principal = context.Principal;
            if (principal is null)
            {
                context.Fail("missing_principal");
                return;
            }

            var provisioner = context.HttpContext.RequestServices.GetRequiredService<IUserProvisioner>();
            try
            {
                var result = await provisioner
                    .EnsureUserAsync(principal, context.HttpContext.RequestAborted)
                    .ConfigureAwait(false);
                if (result.Account is null)
                {
                    context.Fail(result.RejectionReason ?? "user_rejected");
                    return;
                }

                context.HttpContext.Items[HttpContextCurrentUser.AccountItemKey] = result.Account;
            }
            catch (Exception exception)
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("RadPlan.Security.Authentication");
                logger.LogError(exception, "User provisioning failed during token validation");
                context.Fail("user_provisioning_failed");
            }
        },
        OnChallenge = async context =>
        {
            context.HandleResponse();
            if (context.Response.HasStarted)
            {
                return;
            }

            var expired = context.AuthenticateFailure is SecurityTokenExpiredException;
            var failure = context.AuthenticateFailure?.Message;
            var (code, detail) = expired
                ? ("session_expired", "The session has expired. Sign in again to continue.")
                : failure == "user_disabled"
                    ? (RadPlanErrorCodes.Unauthorized, "This account is disabled. Contact a site administrator.")
                    : failure == "user_provisioning_failed"
                        ? (RadPlanErrorCodes.ServiceUnavailable, "The account could not be verified because the user store is unavailable. Retry shortly.")
                        : (RadPlanErrorCodes.Unauthorized, "Authentication is required. Supply a valid bearer token.");

            context.Response.StatusCode = code == RadPlanErrorCodes.ServiceUnavailable
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/problem+json";
            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            {
                context.Response.Headers.WWWAuthenticate = expired
                    ? "Bearer error=\"invalid_token\", error_description=\"The token has expired\""
                    : "Bearer";
            }

            var problem = new ProblemDocument
            {
                Title = expired ? "Session expired" : "Unauthorized",
                Status = context.Response.StatusCode,
                Detail = detail,
                Code = code,
                TraceId = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier,
            };

            // Authentication failures are audited best-effort (T1.5.3): the deny decision is already
            // made and must reach the caller even if the audit store is degraded; the audit schema
            // itself fails readiness when missing, so the gap is observable.
            await TryAppendAuditEventAsync(
                context.HttpContext,
                AuditActions.AuthChallengeFailed,
                "denied",
                new Dictionary<string, object?>
                {
                    ["reason"] = code,
                },
                context.HttpContext.RequestAborted).ConfigureAwait(false);

            await context.Response.WriteAsync(
                JsonSerializer.Serialize(problem, ProblemJsonOptions),
                context.HttpContext.RequestAborted).ConfigureAwait(false);
        },
        OnForbidden = async context =>
        {
            if (context.Response.HasStarted)
            {
                return;
            }

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/problem+json";
            var problem = new ProblemDocument
            {
                Title = "Forbidden",
                Status = StatusCodes.Status403Forbidden,
                Detail = "You do not have permission to perform this action.",
                Code = RadPlanErrorCodes.Forbidden,
                TraceId = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier,
            };

            await TryAppendAuditEventAsync(
                context.HttpContext,
                AuditActions.AuthForbidden,
                "denied",
                new Dictionary<string, object?>(),
                context.HttpContext.RequestAborted).ConfigureAwait(false);

            await context.Response.WriteAsync(
                JsonSerializer.Serialize(problem, ProblemJsonOptions),
                context.HttpContext.RequestAborted).ConfigureAwait(false);
        },
    };

    private static readonly JsonSerializerOptions ProblemJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Best-effort audit append for authentication outcomes (T1.5.3). Unlike privileged/clinical
    /// operations, the deny decision must always reach the caller; an audit-store problem here is
    /// logged, not propagated. The audit schema health check keeps the gap observable.
    /// </summary>
    private static async Task TryAppendAuditEventAsync(
        HttpContext httpContext,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> payload,
        CancellationToken cancellationToken)
    {
        try
        {
            var auditTrail = httpContext.RequestServices.GetService<IAuditTrail>();
            if (auditTrail is null)
            {
                return;
            }

            await auditTrail.AppendAsync(
                new AuditEventDraft
                {
                    Action = action,
                    Outcome = outcome,
                    ActorIdentity = httpContext.User.FindFirst("iss") is { } issuer
                        && httpContext.User.FindFirst("sub") is { } subject
                        ? $"{issuer.Value}|{subject.Value}"
                        : "anonymous",
                    Payload = payload,
                    CorrelationId = httpContext.TraceIdentifier,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client gone: nothing to record.
        }
        catch (Exception exception)
        {
            var logger = httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("RadPlan.Security.Authentication");
            logger.LogError(exception, "Failed to record audit event {Action}", action);
        }
    }
}
