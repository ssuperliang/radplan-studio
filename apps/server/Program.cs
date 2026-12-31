using RadPlan.Capabilities;
using RadPlan.Contracts.Errors;
using RadPlan.Server.Capabilities;
using RadPlan.Server.Configuration;
using RadPlan.Server.Health;
using RadPlan.Server.OpenApi;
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
// can branch on code rather than parsing titles. See docs/architecture/api-contract-conventions.md.
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        if (!context.ProblemDetails.Extensions.ContainsKey("code"))
        {
            var status = context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode;
            context.ProblemDetails.Extensions["code"] = RadPlanErrorCodes.ForStatusCode(status);
        }
    };
});

// Versioned OpenAPI contract (v1). The server owns generation; the committed snapshot lives in
// src/Contracts/openapi/radplan-api-v1.json and feeds TypeScript client generation.
builder.Services.AddOpenApi(RadPlanOpenApiDocument.DocumentName, options =>
    options.AddDocumentTransformer(RadPlanOpenApiDocument.TransformAsync));

builder.Services.AddHealthChecks()
    .AddCheck<SelfHealthCheck>("self", tags: [HealthCheckTags.Ready]);

// Site capability registry: gates modalities, engines, workflows and interfaces by licence,
// commissioning and regional authorization (TPS-FR-126/164). Invalid configuration fails startup.
builder.Services.AddCapabilityRegistry(builder.Configuration);

var app = builder.Build();

// Uniform ProblemDetails responses for unhandled errors and empty status-code responses.
app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapOpenApi();
app.MapHealthEndpoints();
app.MapVersionEndpoint();
app.MapCapabilityEndpoints();

app.Run();

public partial class Program;
