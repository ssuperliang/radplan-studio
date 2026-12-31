using Microsoft.Extensions.Options;
using RadPlan.Artifacts;
using RadPlan.Capabilities;
using RadPlan.Persistence;
using RadPlan.Security.Authentication;
using RadPlan.Security.Http;
using RadPlan.Server.Artifacts;
using RadPlan.Server.Capabilities;
using RadPlan.Server.Configuration;
using RadPlan.Server.Health;
using RadPlan.Server.OpenApi;
using RadPlan.Server.Persistence;
using RadPlan.Server.Security;
using RadPlan.Server.ProblemDetails;
using RadPlan.Server.Versioning;

var builder = WebApplication.CreateBuilder(args);

// Configuration layers (standard ASP.NET Core precedence, later sources override earlier):
//   appsettings.json
//   -> appsettings.{Environment}.json
//   -> user secrets (Development only)
//   -> environment variables (Section__Key)
//   -> command line arguments (--Section:Key=value)

// Dependency injection: options are bound from configuration and validated at startup,
// so an invalid deployment fails fast with an actionable message instead of serving traffic.
builder.Services
    .AddOptions<ServerOptions>()
    .Bind(builder.Configuration.GetSection(ServerOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Every problem response carries a stable machine-readable code alongside the traceId, so clients
// can branch on code rather than parsing titles, and can correlate failures with server logs and
// the audit trail. See docs/architecture/api-contract-conventions.md.
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = RadPlanProblemDetailsConvention.Customize);

// Versioned OpenAPI contract (v1). The server owns generation; the committed snapshot lives in
// src/Contracts/openapi/radplan-api-v1.json and feeds TypeScript client generation.
builder.Services.AddOpenApi(RadPlanOpenApiDocument.DocumentName, options =>
{
    options.AddDocumentTransformer(RadPlanOpenApiDocument.TransformAsync);
    options.AddOperationTransformer(RadPlanOpenApiDocument.AddOperationSecurityAsync);
});

// PostgreSQL persistence foundation (F1.3). Registration is optional at boot so contract-only
// hosts and development shells work without a database; deployments set Persistence:ConnectionString.
// The readiness check reports Healthy with configured=false when no database is configured, and
// fails closed when a configured database is unreachable or holds an incompatible schema.
builder.Services.AddPersistence(builder.Configuration);

// Immutable content-addressed artifact store (F1.3). Filesystem is the local default; production
// deployments select the S3-compatible backend via Artifacts configuration.
builder.Services.AddArtifacts(builder.Configuration);

// Enterprise OIDC/JWT authentication, JIT user provisioning and secure-by-default authorization.
// Bootstrap endpoints (health, version, capabilities, OpenAPI) opt out with AllowAnonymous.
builder.Services.AddRadPlanSecurity(builder.Configuration, builder.Environment);

builder.Services.AddHealthChecks()
    .AddCheck<SelfHealthCheck>("self", tags: [HealthCheckTags.Ready])
    .AddCheck<PostgresSchemaHealthCheck>("postgresql", tags: [HealthCheckTags.Ready]);

// Site capability registry: gates modalities, engines, workflows and interfaces by licence,
// commissioning and regional authorization (TPS-FR-126/164). Invalid configuration fails startup.
builder.Services.AddCapabilityRegistry(builder.Configuration);

var app = builder.Build();

// Controlled deployment option: apply pending migrations before serving traffic. Off by default;
// startup fails if the database is unreachable or migrations fail, rather than serving on a stale schema.
if (app.Services.GetRequiredService<IOptions<PersistenceOptions>>().Value.ApplyMigrationsOnStartup)
{
    await app.Services.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
}

// Uniform ProblemDetails responses for unhandled errors and empty status-code responses.
app.UseExceptionHandler();
app.UseStatusCodePages();
// API responses can contain patient information: never cache them in browsers or proxies.
app.UseNoStoreApiCachePolicy();
app.UseAuthentication();
// Secure by default: every matched endpoint requires an authenticated user (fallback policy)
// unless it opts out. Requests that match no endpoint (unknown route -> 404, wrong method -> 405
// set by routing) skip authorization and flow to the problem-details status code pages instead of
// receiving an authentication challenge. UseAuthorization must be registered on the main pipeline
// (not only inside a branch) so the host suppresses its implicit early authorization middleware.
app.Use(async (context, next) =>
{
    var endpoint = context.GetEndpoint();
    if (endpoint is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    if (endpoint is not RouteEndpoint)
    {
        // Routing synthesizes a non-route endpoint for path matches with an unsupported HTTP method;
        // bypass authorization for it so the stable 405 method_not_allowed problem is returned.
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        return;
    }

    await next(context);
});
app.UseAuthorization();

app.MapOpenApi().AllowAnonymous();
app.MapHealthEndpoints();
app.MapVersionEndpoint();
app.MapCapabilityEndpoints();
app.MapSchemaEndpoint();
app.MapSessionEndpoint();
app.MapArtifactEndpoints();

app.Run();

public partial class Program;
