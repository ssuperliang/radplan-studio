using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace RadPlan.Server.OpenApi;

/// <summary>
/// Deterministic document-level customization for the versioned HTTP contract. Adds the shared
/// <c>Problem</c> envelope, the <c>EntityId</c> format, reusable pagination parameters and the
/// bearer authentication scheme so that generated clients receive the same standardized building
/// blocks as the server.
/// </summary>
internal static class RadPlanOpenApiDocument
{
    public const string DocumentName = "v1";
    public const string ApiVersion = "1.0.0";

    /// <summary>Component name of the JWT bearer security scheme declared in the contract.</summary>
    public const string BearerSchemeName = "bearerAuth";

    public static Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "RadPlan Studio API",
            Version = ApiVersion,
            Description = "Versioned HTTP contract for RadPlan Studio. Errors use RFC 9457 problem responses with a stable code and traceId.",
        };

        // Relative server URL keeps the committed snapshot independent of the host that generated it.
        document.Servers = [new OpenApiServer { Url = "/" }];

        var components = document.Components ?? new OpenApiComponents();
        document.Components = components;
        components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        components.Parameters ??= new Dictionary<string, IOpenApiParameter>();
        components.Schemas["Problem"] = CreateProblemSchema();
        components.Schemas["EntityId"] = CreateEntityIdSchema();
        components.Parameters["Limit"] = CreateLimitParameter();
        components.Parameters["Cursor"] = CreateCursorParameter();

        // Authentication is part of the contract: every endpoint except the anonymous bootstrap
        // surface requires an OIDC/JWT bearer token (secure-by-default fallback policy).
        components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        components.SecuritySchemes[BearerSchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "OIDC/JWT access token sent as `Authorization: Bearer <token>`. Required on every endpoint that does not declare an empty `security` list.",
        };

        // Endpoints declaring .ProducesProblem() initially reference the framework's weaker
        // ProblemDetails schema (no code/traceId). Point every problem+json response at the
        // canonical Problem schema and drop the unused generated type so generated clients see a
        // single error envelope.
        foreach (var path in document.Paths.Values)
        {
            if (path is not OpenApiPathItem pathItem || pathItem.Operations is null)
            {
                continue;
            }

            foreach (var operation in pathItem.Operations.Values)
            {
                if (operation.Responses is null)
                {
                    continue;
                }

                foreach (var response in operation.Responses.Values)
                {
                    if (response.Content is not null
                        && response.Content.TryGetValue("application/problem+json", out var mediaType)
                        && mediaType.Schema is not null)
                    {
                        mediaType.Schema = new OpenApiSchemaReference("Problem", document);
                    }
                }
            }
        }

        components.Schemas.Remove("ProblemDetails");

        return Task.CompletedTask;
    }

    /// <summary>
    /// Records the authentication requirement on each operation from the endpoint's own metadata:
    /// endpoints that opt out with <c>AllowAnonymous</c> declare an empty <c>security</c> list,
    /// every other operation requires the bearer scheme. The contract therefore mirrors the
    /// host's secure-by-default authorization instead of duplicating a path allowlist.
    /// </summary>
    public static Task AddOperationSecurityAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        var isAnonymous = context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any();
        operation.Security = isAnonymous
            ? []
            :
            [
                new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(BearerSchemeName, context.Document)] = [],
                },
            ];

        // Conditional clinical writes read If-Match from HttpContext (raw header handling for
        // ETag semantics), so declare the parameter explicitly to keep the contract complete.
        if (string.Equals(operation.OperationId, "UpdateClinicalRevisionContent", StringComparison.Ordinal))
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "If-Match",
                In = ParameterLocation.Header,
                Required = true,
                Description = "Revision token (ETag) of the revision the edit was based on. A mismatch returns 409 revision_conflict; a missing header returns 428 precondition_required.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
        }

        // Durable workspace edit commands (F2.5 T2.5.2) read If-Match and Idempotency-Key from
        // HttpContext; declare both explicitly so the generated client types the full contract.
        if (string.Equals(operation.OperationId, "ExecuteWorkspaceCommand", StringComparison.Ordinal))
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "Idempotency-Key",
                In = ParameterLocation.Header,
                Required = true,
                Description = "Client-generated idempotency key (<= 128 chars). Replaying a committed command with the same payload returns the recorded revision with isReplay=true.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = 128 },
            });
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "If-Match",
                In = ParameterLocation.Header,
                Required = false,
                Description = "Required for draft_update (expected draft revision token). Optional for draft_create to pin the expected current latest token. Missing on draft_update returns 428.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String },
            });
        }

        return Task.CompletedTask;
    }

    private static OpenApiSchema CreateProblemSchema() => new()
    {
        Type = JsonSchemaType.Object,
        Description = "RFC 9457 problem response with a stable machine-readable code and a traceId for log/audit correlation.",
        Properties = new Dictionary<string, IOpenApiSchema>
        {
            ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri", Description = "Problem type URI." },
            ["title"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Short human-readable summary." },
            ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Description = "HTTP status code." },
            ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Actionable explanation for this occurrence." },
            ["instance"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Request path that produced the problem." },
            ["code"] = new OpenApiSchema
            {
                Type = JsonSchemaType.String,
                Pattern = "^[a-z][a-z0-9_]*$",
                Description = "Stable machine-readable error code (see RadPlanErrorCodes); never branch on prose.",
            },
            ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Trace identifier for logs and audit correlation." },
            ["errors"] = new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "Field-level validation failures keyed by JSON path.",
                AdditionalProperties = new OpenApiSchema
                {
                    Type = JsonSchemaType.Array,
                    Items = new OpenApiSchema { Type = JsonSchemaType.String },
                },
            },
        },
        Required = new HashSet<string>(StringComparer.Ordinal) { "title", "status", "code", "traceId" },
    };

    private static OpenApiSchema CreateEntityIdSchema() => new()
    {
        Type = JsonSchemaType.String,
        Format = "uuid",
        Pattern = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        Description = "Canonical lowercase UUID string identifying a clinical or platform object. Opaque to clients and never a database integer.",
    };

    private static OpenApiParameter CreateLimitParameter() => new()
    {
        Name = "limit",
        In = ParameterLocation.Query,
        Required = false,
        Description = "Page size (1-200, default 50).",
        Schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Integer,
            Minimum = "1",
            Maximum = "200",
            Default = JsonValue.Create(50),
        },
    };

    private static OpenApiParameter CreateCursorParameter() => new()
    {
        Name = "cursor",
        In = ParameterLocation.Query,
        Required = false,
        Description = "Opaque forward cursor returned as nextCursor by the previous page.",
        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
    };
}
