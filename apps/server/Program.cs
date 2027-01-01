using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using RadPlan.Artifacts;
using RadPlan.Audit;
using RadPlan.Capabilities;
using RadPlan.Persistence;
using RadPlan.Security.Authentication;
using RadPlan.Security.Http;
using RadPlan.Server.Artifacts;
using RadPlan.Server.Capabilities;
using RadPlan.Server.Audit;
using RadPlan.Server.Clinical;
using RadPlan.Server.Configuration;
using RadPlan.Server.Diagnostics;
using RadPlan.Server.Explorer;
using RadPlan.Server.Health;
using RadPlan.Server.Import;
using RadPlan.Server.Interoperability;
using RadPlan.Server.Logging;
using RadPlan.Server.Telemetry;
using RadPlan.Server.OpenApi;
using RadPlan.Server.Persistence;
using RadPlan.Server.ProblemDetails;
using RadPlan.Server.Security;
using RadPlan.Server.Versioning;
using RadPlan.Server.Workspace;
using Serilog;
using Serilog.Events;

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

// Structured logging (T1.5.1, ADR-009): Serilog with a JSON console sink, service-identity and
// trace-correlation enrichers and pipeline-level PHI/secret redaction. Configuration is validated
// at startup; a host configured with no sink or an invalid level fails fast instead of silently
// discarding diagnostics.
builder.Services
    .AddOptions<SerilogLoggingOptions>()
    .Bind(builder.Configuration.GetSection(SerilogLoggingOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<SerilogLoggingOptions>, SerilogLoggingOptionsValidator>();
builder.Host.UseSerilog((context, services, configuration) => LoggingSetup.Configure(
    configuration,
    services.GetRequiredService<IOptions<SerilogLoggingOptions>>(),
    services.GetRequiredService<IOptions<ServerOptions>>(),
    context.HostingEnvironment,
    services));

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

// Interoperability sources (F2.3): configured connectors wired behind the unified port (ADR-012
// rule 4) plus the capability-profile service registry. Sources are optional; deployments bind
// Interop:Sources (kind/label/options per endpoint; secrets via configuration, never logged).
// Connector HTTP client: redirects are disabled so a configured endpoint can never bounce an
// authenticated request (or a manifest contentUrl fetch) to another origin (SSRF containment).
builder.Services.AddHttpClient("InteropSource")
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.Configure<List<InteropConnectorRegistry.ConfiguredSource>>(
    builder.Configuration.GetSection("Interop:Sources"));
builder.Services.AddSingleton<InteropConnectorRegistry>();

// Immutable content-addressed artifact store (F1.3). Filesystem is the local default; production
// deployments select the S3-compatible backend via Artifacts configuration.
builder.Services.AddArtifacts(builder.Configuration);

// Tamper-evident clinical audit trail (T1.5.3, ADR-009): append-only hash-chained events with a
// readiness check; enabled hosts refuse to serve traffic when the audit schema is missing.
builder.Services.AddAuditTrail(builder.Configuration);

// Enterprise OIDC/JWT authentication, JIT user provisioning and secure-by-default authorization.
// Bootstrap endpoints (health, version, capabilities, OpenAPI) opt out with AllowAnonymous.
builder.Services.AddRadPlanSecurity(builder.Configuration, builder.Environment);

builder.Services.AddHealthChecks()
    .AddCheck<SelfHealthCheck>("self", tags: [HealthCheckTags.Ready])
    .AddCheck<PostgresSchemaHealthCheck>("postgresql", tags: [HealthCheckTags.Ready]);

// Site capability registry: gates modalities, engines, workflows and interfaces by licence,
// commissioning and regional authorization (TPS-FR-126/164). Invalid configuration fails startup.
builder.Services.AddCapabilityRegistry(builder.Configuration);

// OpenTelemetry traces/metrics (T1.5.2, ADR-009): ASP.NET Core/HttpClient instrumentation plus the
// RadPlan.Server activity source and meter; OTLP export is opt-in and validated at startup. No
// collector is required for local or CI runs.
builder.Services.AddRadPlanTelemetry(builder.Configuration);

// Record the effective-configuration fingerprint as the first audit event of each run (T1.5.3);
// fails startup when the audit schema is missing so the trail cannot silently fall behind.
builder.Services.AddHostedService<ConfigurationAuditEventService>();

// Readiness gauges for Prometheus scraping (T1.5.4): polls the ready-tagged checks every 30 s and
// exports radplan.server.readiness{check} without ever scraping health checks on demand.
builder.Services.AddHostedService<HealthMetricsCollector>();

var app = builder.Build();

// Structured request logging with correlation (T1.5.1): every request logs one event carrying the
// trace ID that ProblemDetails exposes, so a response can be traced to its log line (and audit
// events) with one identifier. 5xx responses are logged as errors; health probes are demoted to
// debug so routine readiness polling does not drown operational signals.
app.UseMiddleware<RequestLoggingMiddleware>();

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
app.MapAuditEndpoints();
app.MapDiagnosticsEndpoints();

// Prometheus scrape endpoint (T1.5.4): aggregate counters/gauges only, no PHI. Anonymous by
// default (like the health probes) so operators scrape without credentials, guarded at the network
// boundary. Telemetry:Prometheus:RequireAuthentication=true (review fix, configurable) drops the
// anonymous opt-out so the host's authenticated-by-default fallback policy requires a valid
// session/token for /metrics instead.
var telemetryOptions = app.Services.GetRequiredService<IOptions<TelemetryOptions>>().Value;
if (telemetryOptions.Prometheus.Enabled)
{
    var metricsEndpoint = app.MapPrometheusScrapingEndpoint("/metrics");
    if (!telemetryOptions.Prometheus.RequireAuthentication)
    {
        metricsEndpoint.AllowAnonymous();
    }
}
app.MapArtifactEndpoints();
app.MapClinicalEndpoints();
app.MapClinicalFreshnessEndpoints();
app.MapImportEndpoints();
app.MapExplorerEndpoints();
app.MapWorkspaceEndpoints();
app.MapWorkspaceCommandEndpoints();
app.MapWorkspaceRecoveryEndpoints();
app.MapInteropEndpoints();
app.MapOutboundTransferEndpoints();

app.Run();

public partial class Program;
