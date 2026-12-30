using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RadPlan.Server.Configuration;
using RadPlan.Server.Health;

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

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddCheck<SelfHealthCheck>("self", tags: [HealthCheckTags.Ready]);

var app = builder.Build();

// Uniform ProblemDetails responses for unhandled errors and empty status-code responses.
app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = HealthResponseWriter.WriteAsync,
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains(HealthCheckTags.Ready),
    ResponseWriter = HealthResponseWriter.WriteAsync,
});

app.Run();

public partial class Program;
