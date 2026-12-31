using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using RadPlan.Artifacts;
using RadPlan.Contracts.Artifacts;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Security.Artifacts;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;
using RadPlan.Server.Telemetry;

namespace RadPlan.Server.Artifacts;

/// <summary>
/// Short-lived artifact access. Issuing a token requires an authenticated user with the
/// <c>artifact.read</c> permission; downloading requires the authenticated user, the same
/// permission and an unexpired artifact token bound to that user and artifact hash. Responses are
/// marked <c>Cache-Control: no-store</c> and <c>X-Content-Type-Options: nosniff</c>.
/// </summary>
public static class ArtifactEndpoints
{
    public const string AccessTokenRoute = "/api/v1/artifacts/{sha256}/access-tokens";
    public const string DownloadRoute = "/api/v1/artifacts/{sha256}";
    public const string ArtifactTokenHeader = "X-RadPlan-Artifact-Token";

    public static IEndpointRouteBuilder MapArtifactEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                AccessTokenRoute,
                (string sha256, ICurrentUser currentUser, IArtifactAccessTokenService tokens, HttpContext httpContext) =>
                    IssueAccessToken(sha256, currentUser, tokens, httpContext))
            .RequirePermission(PermissionKeys.ArtifactRead)
            .WithName("IssueArtifactAccessToken")
            .WithTags("Artifacts")
            .Produces<ArtifactAccessGrant>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                DownloadRoute,
                async (
                    string sha256,
                    [FromHeader(Name = ArtifactTokenHeader)] string? artifactToken,
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    IArtifactAccessTokenService tokens,
                    ArtifactService artifacts) =>
                    await DownloadAsync(sha256, artifactToken, httpContext, currentUser, tokens, artifacts))
            .RequirePermission(PermissionKeys.ArtifactRead)
            .WithName("DownloadArtifact")
            .WithTags("Artifacts")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static IResult IssueAccessToken(
        string sha256,
        ICurrentUser currentUser,
        IArtifactAccessTokenService tokens,
        HttpContext httpContext)
    {
        var account = currentUser.Account;
        if (account is null)
        {
            return Problem(
                httpContext,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Authentication is required. Supply a valid bearer token.",
                RadPlanErrorCodes.Unauthorized);
        }

        try
        {
            return Results.Ok(RadPlanTelemetry.Track("artifact_access_token", () => tokens.Issue(account, sha256)));
        }
        catch (ArgumentException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status400BadRequest,
                "Invalid artifact identifier",
                exception.Message,
                RadPlanErrorCodes.ValidationFailed);
        }
        catch (ArtifactAccessException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Artifact access unavailable",
                exception.Message,
                RadPlanErrorCodes.ServiceUnavailable);
        }
    }

    private static async Task<IResult> DownloadAsync(
        string sha256,
        string? artifactToken,
        HttpContext httpContext,
        ICurrentUser currentUser,
        IArtifactAccessTokenService tokens,
        ArtifactService artifacts)
    {
        var account = currentUser.Account;
        if (account is null)
        {
            return Problem(
                httpContext,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "Authentication is required. Supply a valid bearer token.",
                RadPlanErrorCodes.Unauthorized);
        }

        ArtifactAccessDecision decision;
        try
        {
            decision = tokens.Validate(artifactToken, sha256, account.UserId);
        }
        catch (ArgumentException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status400BadRequest,
                "Invalid artifact identifier",
                exception.Message,
                RadPlanErrorCodes.ValidationFailed);
        }
        catch (ArtifactAccessException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status503ServiceUnavailable,
                "Artifact access unavailable",
                exception.Message,
                RadPlanErrorCodes.ServiceUnavailable);
        }

        if (!decision.Allowed)
        {
            var scopeViolation = decision.Reason is ArtifactAccessValidation.SubjectMismatch
                or ArtifactAccessValidation.ArtifactMismatch;
            var detail = decision.Reason switch
            {
                ArtifactAccessValidation.TokenMissing =>
                    "An artifact access token is required in the X-RadPlan-Artifact-Token header. Request one with POST /api/v1/artifacts/{sha256}/access-tokens.",
                ArtifactAccessValidation.Expired =>
                    "The artifact access token has expired. Request a new short-lived token.",
                ArtifactAccessValidation.SubjectMismatch =>
                    "The artifact access token was issued to a different user.",
                ArtifactAccessValidation.ArtifactMismatch =>
                    "The artifact access token is not valid for this artifact.",
                ArtifactAccessValidation.InvalidSignature =>
                    "The artifact access token signature is invalid.",
                _ => "The artifact access token is malformed.",
            };

            return Problem(
                httpContext,
                scopeViolation ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized,
                scopeViolation ? "Forbidden" : "Unauthorized",
                detail,
                scopeViolation ? RadPlanErrorCodes.Forbidden : RadPlanErrorCodes.Unauthorized);
        }

        try
        {
            var stream = await RadPlanTelemetry
                .TrackAsync(
                    "artifact_download",
                    () => artifacts.OpenReadAsync(sha256, httpContext.RequestAborted),
                    httpContext.RequestAborted)
                .ConfigureAwait(false);
            httpContext.Response.Headers.CacheControl = "no-store";
            httpContext.Response.Headers.Pragma = "no-cache";
            httpContext.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Stream(stream, contentType: "application/octet-stream", enableRangeProcessing: false);
        }
        catch (ArtifactNotFoundException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status404NotFound,
                "Artifact not found",
                exception.Message,
                exception.Code);
        }
        catch (ArtifactIntegrityException exception)
        {
            return Problem(
                httpContext,
                StatusCodes.Status409Conflict,
                "Artifact integrity failure",
                exception.Message,
                exception.Code);
        }
    }

    private static IResult Problem(HttpContext httpContext, int statusCode, string title, string detail, string code) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier,
            });
}
