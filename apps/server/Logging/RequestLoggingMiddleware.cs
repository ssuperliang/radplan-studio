using System.Diagnostics;

namespace RadPlan.Server.Logging;

/// <summary>
/// Structured request logging (T1.5.1, ADR-009): one event per request carrying method, path,
/// status code, elapsed milliseconds and the correlation trace ID that ProblemDetails exposes.
/// Implemented on top of <see cref="ILogger{TCategoryName}"/> so events flow through the host's
/// per-environment logger pipeline (and therefore the Serilog sinks) deterministically, instead of
/// depending on Serilog's process-wide static logger.
/// </summary>
public sealed class RequestLoggingMiddleware
{
    private const string MessageTemplate =
        "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {ElapsedMilliseconds:0.0} ms (trace {TraceId})";

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            var level = LevelFor(context);
            if (_logger.IsEnabled(level))
            {
                _logger.Log(
                    level,
                    MessageTemplate,
                    context.Request.Method,
                    context.Request.Path.Value ?? string.Empty,
                    context.Response.StatusCode,
                    stopwatch.Elapsed.TotalMilliseconds,
                    Activity.Current?.Id ?? context.TraceIdentifier);
            }
        }
    }

    private static LogLevel LevelFor(HttpContext context)
    {
        if (context.Response.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            return LogLevel.Error;
        }

        if (context.Request.Path.StartsWithSegments("/health"))
        {
            return LogLevel.Debug;
        }

        return LogLevel.Information;
    }
}
