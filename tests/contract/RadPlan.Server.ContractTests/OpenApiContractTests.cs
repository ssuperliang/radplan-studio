using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Pagination;
using Xunit;

namespace RadPlan.Server.ContractTests;

/// <summary>
/// Verifies that the server's generated OpenAPI document, its live responses and the committed
/// contract snapshot (which feeds TypeScript generation) describe the same v1 contract.
/// Set <c>RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1</c> to refresh src/Contracts/openapi/radplan-api-v1.json.
/// </summary>
public sealed class OpenApiContractTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string SnapshotRelativePath = "src/Contracts/openapi/radplan-api-v1.json";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly WebApplicationFactory<Program> _factory;

    public OpenApiContractTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task OpenApi_document_matches_committed_v1_snapshot()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var live = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        var snapshotPath = Path.Combine(RepositoryRoot(), SnapshotRelativePath);

        if (Environment.GetEnvironmentVariable("RADPLAN_UPDATE_OPENAPI_SNAPSHOT") == "1")
        {
            var formatted = live!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            await File.WriteAllTextAsync(snapshotPath, formatted);
        }

        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(snapshotPath));

        Assert.True(
            JsonNode.DeepEquals(snapshot, live),
            "Server-generated OpenAPI differs from the committed snapshot. Regenerate with RADPLAN_UPDATE_OPENAPI_SNAPSHOT=1 and rerun the TypeScript generator.");
    }

    [Fact]
    public async Task Versioned_contract_declares_standard_components()
    {
        var document = await LoadSnapshotAsync();

        Assert.Equal("3.1.1", document["openapi"]?.GetValue<string>());
        Assert.Equal("RadPlan Studio API", document["info"]?["title"]?.GetValue<string>());
        Assert.Equal("1.0.0", document["info"]?["version"]?.GetValue<string>());

        var schemas = document["components"]!["schemas"]!.AsObject();
        Assert.Contains("Problem", schemas.Select(pair => pair.Key));
        Assert.Contains("EntityId", schemas.Select(pair => pair.Key));
        Assert.Contains("HealthResponse", schemas.Select(pair => pair.Key));
        Assert.Contains("HealthCheckEntry", schemas.Select(pair => pair.Key));
        Assert.Contains("CapabilityOverview", schemas.Select(pair => pair.Key));
        Assert.Contains("CapabilityAvailability", schemas.Select(pair => pair.Key));
        Assert.Contains("CapabilityBlocker", schemas.Select(pair => pair.Key));
        Assert.Contains("ServiceVersion", schemas.Select(pair => pair.Key));
        Assert.Contains("SchemaStatus", schemas.Select(pair => pair.Key));
        Assert.Contains("SessionInfo", schemas.Select(pair => pair.Key));
        Assert.DoesNotContain("ProblemDetails", schemas.Select(pair => pair.Key));

        var parameters = document["components"]!["parameters"]!.AsObject();
        Assert.Equal("limit", parameters["Limit"]?["name"]?.GetValue<string>());
        Assert.Equal("cursor", parameters["Cursor"]?["name"]?.GetValue<string>());

        var paths = document["paths"]!.AsObject();
        Assert.Contains("/health/live", paths.Select(pair => pair.Key));
        Assert.Contains("/health/ready", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/capabilities", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/capabilities/{capabilityKey}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/version", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/system/schema", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/session", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/artifacts/{sha256}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/artifacts/{sha256}/access-tokens", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/audit/events", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/audit/verify", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/diagnostics/operations", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/diagnostics/operations/stale-reconcile", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/{revisionId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/{revisionId}/content", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/{revisionId}/approval", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/objects/{objectId}/edit-lease", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/edit-leases/{leaseId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/edit-leases/{leaseId}/renewal", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/{revisionId}/compatibility", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/{revisionId}/compatibility/migration", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/mode", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/clinical/revisions/freshness", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging/batches", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging/batches/{batchId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging/batches/{batchId}/resolution", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging/batches/{batchId}/preview", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/import/staging/batches/{batchId}/publish", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/capability-profiles", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/capability-profiles/refresh", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/capability-profiles/verify", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/outbound-transfers", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/outbound-transfers/{id}/attempt", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/outbound-transfers/{id}/retry", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/interoperability/outbound-transfers/{id}/reconcile", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/explorer/patients", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/explorer/patients/{patientId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/explorer/search", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/workspaces", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/workspaces/{workspaceId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/workspace-commands", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/workspace-commands/{commandId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/workspaces/{workspaceId}/recovery", paths.Select(pair => pair.Key));

        var workspaceCommand = paths["/api/v1/workspace-commands"]!["post"]!;
        var wsCmdParams = workspaceCommand["parameters"]!.AsArray();
        Assert.Contains(wsCmdParams, p => p!["name"]?.GetValue<string>() == "Idempotency-Key" && p["required"]?.GetValue<bool>() == true);
        Assert.Contains(wsCmdParams, p => p!["name"]?.GetValue<string>() == "If-Match");
        Assert.Contains("428", workspaceCommand["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("423", workspaceCommand["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("409", workspaceCommand["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("/api/v1/explorer/patients/{patientId}/objects/{objectId}", paths.Select(pair => pair.Key));
        Assert.Contains("/api/v1/explorer/patients/{patientId}/objects/{objectId}/revisions/{revisionId}", paths.Select(pair => pair.Key));

        // Conditional clinical writes declare the mandatory If-Match header (F2.1 T2.1.5).
        var contentUpdate = paths["/api/v1/clinical/revisions/{revisionId}/content"]!["put"]!;
        var ifMatch = contentUpdate["parameters"]!.AsArray().Single(parameter =>
            parameter!["name"]?.GetValue<string>() == "If-Match")!;
        Assert.Equal("header", ifMatch["in"]?.GetValue<string>());
        Assert.True(ifMatch["required"]?.GetValue<bool>());
        Assert.Contains("428", contentUpdate["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("423", contentUpdate["responses"]!.AsObject().Select(pair => pair.Key));

        // Review fixes F3–F8: the typed error semantics are part of the wire contract, so the
        // problem responses they rely on are declared on the affected operations.
        var approval = paths["/api/v1/clinical/revisions/{revisionId}/approval"]!["post"]!;
        Assert.Contains("404", approval["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("409", approval["responses"]!.AsObject().Select(pair => pair.Key));

        var compatibility = paths["/api/v1/clinical/revisions/{revisionId}/compatibility"]!["get"]!;
        Assert.Contains("404", compatibility["responses"]!.AsObject().Select(pair => pair.Key));

        var migration = paths["/api/v1/clinical/revisions/{revisionId}/compatibility/migration"]!["post"]!;
        Assert.Contains("400", migration["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("404", migration["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("409", migration["responses"]!.AsObject().Select(pair => pair.Key));

        var leaseAcquire = paths["/api/v1/clinical/objects/{objectId}/edit-lease"]!["post"]!;
        Assert.Contains("404", leaseAcquire["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("423", leaseAcquire["responses"]!.AsObject().Select(pair => pair.Key));

        var leaseRenewal = paths["/api/v1/clinical/edit-leases/{leaseId}/renewal"]!["post"]!;
        Assert.Contains("404", leaseRenewal["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("409", leaseRenewal["responses"]!.AsObject().Select(pair => pair.Key));

        var staleReconcile = paths["/api/v1/diagnostics/operations/stale-reconcile"]!["post"]!;
        Assert.Contains("403", staleReconcile["responses"]!.AsObject().Select(pair => pair.Key));
        Assert.Contains("503", staleReconcile["responses"]!.AsObject().Select(pair => pair.Key));
    }

    [Fact]
    public async Task OpenApi_declares_bearer_security_on_protected_operations_and_none_on_bootstrap_surface()
    {
        var document = await LoadSnapshotAsync();

        var schemes = document["components"]!["securitySchemes"]!.AsObject();
        var bearer = schemes["bearerAuth"]!;
        Assert.Equal("http", bearer["type"]?.GetValue<string>());
        Assert.Equal("bearer", bearer["scheme"]?.GetValue<string>());
        Assert.Equal("JWT", bearer["bearerFormat"]?.GetValue<string>());

        var anonymousRoutes = new HashSet<string>(StringComparer.Ordinal)
        {
            "/health/live",
            "/health/ready",
            "/api/v1/version",
            "/api/v1/capabilities",
            "/api/v1/capabilities/{capabilityKey}",
        };
        var protectedRoutes = new HashSet<string>(StringComparer.Ordinal)
        {
            "/api/v1/system/schema",
            "/api/v1/session",
            "/api/v1/artifacts/{sha256}",
            "/api/v1/artifacts/{sha256}/access-tokens",
            "/api/v1/audit/events",
            "/api/v1/audit/verify",
            "/api/v1/diagnostics/operations",
            "/api/v1/diagnostics/operations/stale-reconcile",
            "/api/v1/clinical/revisions/{revisionId}",
            "/api/v1/clinical/revisions/{revisionId}/content",
            "/api/v1/clinical/revisions/{revisionId}/approval",
            "/api/v1/clinical/objects/{objectId}/edit-lease",
            "/api/v1/clinical/edit-leases/{leaseId}",
            "/api/v1/clinical/edit-leases/{leaseId}/renewal",
            "/api/v1/clinical/revisions/{revisionId}/compatibility",
            "/api/v1/clinical/revisions/{revisionId}/compatibility/migration",
            "/api/v1/clinical/mode",
            "/api/v1/clinical/revisions/freshness",
            "/api/v1/import/staging",
            "/api/v1/import/staging/batches",
            "/api/v1/import/staging/batches/{batchId}",
            "/api/v1/import/staging/batches/{batchId}/resolution",
            "/api/v1/import/staging/batches/{batchId}/preview",
            "/api/v1/import/staging/batches/{batchId}/publish",
            "/api/v1/interoperability/capability-profiles",
            "/api/v1/interoperability/capability-profiles/refresh",
            "/api/v1/interoperability/capability-profiles/verify",
            "/api/v1/interoperability/outbound-transfers",
            "/api/v1/interoperability/outbound-transfers/{id}/attempt",
            "/api/v1/interoperability/outbound-transfers/{id}/retry",
            "/api/v1/interoperability/outbound-transfers/{id}/reconcile",
            "/api/v1/explorer/patients",
            "/api/v1/explorer/patients/{patientId}",
            "/api/v1/explorer/search",
            "/api/v1/workspaces",
            "/api/v1/workspaces/{workspaceId}",
            "/api/v1/workspace-commands",
            "/api/v1/workspace-commands/{commandId}",
            "/api/v1/workspaces/{workspaceId}/recovery",
            "/api/v1/explorer/patients/{patientId}/objects/{objectId}",
            "/api/v1/explorer/patients/{patientId}/objects/{objectId}/revisions/{revisionId}",
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var path in document["paths"]!.AsObject())
        {
            foreach (var operation in path.Value!.AsObject())
            {
                var security = operation.Value!["security"] as JsonArray;
                Assert.NotNull(security);

                if (anonymousRoutes.Contains(path.Key))
                {
                    Assert.Empty(security!);
                    seen.Add(path.Key);
                }
                else if (protectedRoutes.Contains(path.Key))
                {
                    var requirement = Assert.Single(security!);
                    Assert.NotNull(requirement!["bearerAuth"]);
                    seen.Add(path.Key);
                }
                else
                {
                    Assert.Fail($"Route {path.Key} is not classified as anonymous or bearer-protected in this test.");
                }
            }
        }

        Assert.Equal(anonymousRoutes.Concat(protectedRoutes).Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Problem_schema_matches_shared_problem_document_properties()
    {
        var document = await LoadSnapshotAsync();
        var schema = document["components"]!["schemas"]!["Problem"]!;

        var schemaProperties = schema["properties"]!.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal);
        var contractProperties = typeof(ProblemDocument)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
            .Order(StringComparer.Ordinal);

        Assert.Equal(contractProperties, schemaProperties);

        var required = schema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "title", "status", "code", "traceId" }, required);
    }

    [Fact]
    public async Task Pagination_parameters_match_page_request_limits()
    {
        var document = await LoadSnapshotAsync();
        var limitSchema = document["components"]!["parameters"]!["Limit"]!["schema"]!;

        Assert.Equal(PageRequest.MaxLimit, limitSchema["maximum"]?.GetValue<int>());
        Assert.Equal(1, limitSchema["minimum"]?.GetValue<int>());
        Assert.Equal(PageRequest.DefaultLimit, limitSchema["default"]?.GetValue<int>());
    }

    [Fact]
    public async Task Declared_problem_responses_use_the_canonical_problem_schema()
    {
        var document = await LoadSnapshotAsync();
        var detail = document["paths"]!["/api/v1/capabilities/{capabilityKey}"]!["get"]!["responses"]!["404"]!;
        var schemaRef = detail["content"]!["application/problem+json"]!["schema"]!["$ref"]?.GetValue<string>();

        Assert.Equal("#/components/schemas/Problem", schemaRef);
    }

    [Fact]
    public async Task Capability_overview_response_conforms_to_declared_schemas()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/api/v1/capabilities");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await LoadSnapshotAsync();
        var schemas = document["components"]!["schemas"]!;
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        AssertPropertiesMatchSchema(payload, schemas["CapabilityOverview"]!);
        foreach (var capability in payload["capabilities"]!.AsArray())
        {
            AssertPropertiesMatchSchema(capability!.AsObject(), schemas["CapabilityAvailability"]!);
            foreach (var blocker in capability!["blockers"]!.AsArray())
            {
                AssertPropertiesMatchSchema(blocker!.AsObject(), schemas["CapabilityBlocker"]!);
            }
        }
    }

    [Fact]
    public async Task Version_response_conforms_to_declared_schema()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/api/v1/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await LoadSnapshotAsync();
        var schema = document["components"]!["schemas"]!["ServiceVersion"]!;
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        AssertPropertiesMatchSchema(payload, schema);
        Assert.Equal("v1", payload["apiVersion"]?.GetValue<string>());
    }

    [Fact]
    public async Task Schema_status_response_conforms_to_declared_schema()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            var schemaService = scope.ServiceProvider.GetRequiredService<RadPlan.Persistence.DatabaseSchemaService>();
            await schemaService.ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(roles: ["admin"]));
        using var response = await client.GetAsync("/api/v1/system/schema");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await LoadSnapshotAsync();
        var schema = document["components"]!["schemas"]!["SchemaStatus"]!;
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        AssertPropertiesMatchSchema(payload, schema);
        Assert.Equal("postgresql", payload["provider"]?.GetValue<string>());
    }

    [Fact]
    public async Task Forbidden_schema_response_is_forbidden_problem_naming_required_permission()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            var schemaService = scope.ServiceProvider.GetRequiredService<RadPlan.Persistence.DatabaseSchemaService>();
            await schemaService.ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "contract-planner", roles: ["planner"]));
        using var response = await client.GetAsync("/api/v1/system/schema");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = JsonSerializer.Deserialize<ProblemDocument>(await response.Content.ReadAsStringAsync(), WebJson);
        Assert.NotNull(problem);
        Assert.Equal(RadPlanErrorCodes.Forbidden, problem.Code);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
    }

    [Fact]
    public async Task Session_response_conforms_to_declared_schema()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var factory = TestAuthentication.CreateFactory(connectionString: database.ConnectionString);
        using (var scope = factory.Services.CreateScope())
        {
            var schemaService = scope.ServiceProvider.GetRequiredService<RadPlan.Persistence.DatabaseSchemaService>();
            await schemaService.ApplyMigrationsAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", TestAuthentication.CreateToken(subject: "contract-user", name: "Contract User", roles: ["planner"]));
        using var response = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await LoadSnapshotAsync();
        var schema = document["components"]!["schemas"]!["SessionInfo"]!;
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        AssertPropertiesMatchSchema(payload, schema);
        Assert.Equal("contract-user", payload["subject"]?.GetValue<string>());
    }

    [Fact]
    public async Task Artifact_access_grant_conforms_to_declared_schema_and_endpoints_declare_token_header()
    {
        var secrets = Path.Combine(Path.GetTempPath(), "radplan-contract-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(secrets);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(secrets, "artifact-access.key"), "contract-artifact-access-signing-key-0123456789");
            await using var database = await PostgresTestDatabase.CreateAsync();
            if (!database.IsAvailable) return;

            using var factory = TestAuthentication.CreateFactory(
                connectionString: database.ConnectionString,
                extraConfiguration: new Dictionary<string, string?>
                {
                    ["Secrets:Directory"] = secrets,
                    ["ArtifactAccess:SigningKeyReference"] = "file:artifact-access.key",
                });
            using (var scope = factory.Services.CreateScope())
            {
                var schemaService = scope.ServiceProvider.GetRequiredService<RadPlan.Persistence.DatabaseSchemaService>();
                await schemaService.ApplyMigrationsAsync();
            }

            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", TestAuthentication.CreateToken(subject: "contract-artifact-user", roles: ["planner"]));
            using var response = await client.PostAsync($"/api/v1/artifacts/{new string('a', 64)}/access-tokens", content: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var document = await LoadSnapshotAsync();
            var schema = document["components"]!["schemas"]!["ArtifactAccessGrant"]!;
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            AssertPropertiesMatchSchema(payload, schema);

            var download = document["paths"]!["/api/v1/artifacts/{sha256}"]!["get"]!;
            var header = download["parameters"]!.AsArray()
                .Single(parameter => parameter!["in"]!.GetValue<string>() == "header");
            Assert.Equal("X-RadPlan-Artifact-Token", header!["name"]!.GetValue<string>());
        }
        finally
        {
            try
            {
                Directory.Delete(secrets, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }
    }

    [Fact]
    public async Task Unknown_capability_returns_not_found_problem_conforming_to_schema()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/api/v1/capabilities/modality.made-up");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ProblemDocument>(raw, WebJson);

        Assert.NotNull(problem);
        Assert.Equal(RadPlanErrorCodes.NotFound, problem.Code);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        await AssertProblemPropertiesAreDeclaredAsync(raw);
    }

    [Fact]
    public async Task NotFound_problem_response_conforms_to_problem_schema()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ProblemDocument>(raw, WebJson);

        Assert.NotNull(problem);
        Assert.Equal(404, problem.Status);
        Assert.Equal(RadPlanErrorCodes.NotFound, problem.Code);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        await AssertProblemPropertiesAreDeclaredAsync(raw);
    }

    [Fact]
    public async Task Method_not_allowed_problem_response_maps_to_stable_code()
    {
        using var client = _factory.CreateClient();
        using var response = await client.PostAsync("/health/live", content: null);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);

        var raw = await response.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ProblemDocument>(raw, WebJson);

        Assert.NotNull(problem);
        Assert.Equal(RadPlanErrorCodes.MethodNotAllowed, problem.Code);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        await AssertProblemPropertiesAreDeclaredAsync(raw);
    }

    [Fact]
    public async Task Health_response_conforms_to_health_response_schema()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = await LoadSnapshotAsync();
        var schema = document["components"]!["schemas"]!["HealthResponse"]!;
        var declaredProperties = schema["properties"]!.AsObject().Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var required = schema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        var actualProperties = payload.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(actualProperties, name => Assert.Contains(name, declaredProperties));
        Assert.All(required, name => Assert.Contains(name, actualProperties));
    }

    private static void AssertPropertiesMatchSchema(JsonObject payload, JsonNode schema)
    {
        var declared = schema["properties"]!.AsObject().Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var required = schema["required"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var actual = payload.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(actual, name => Assert.Contains(name, declared));
        Assert.All(required, name => Assert.Contains(name, actual));
    }

    private async Task AssertProblemPropertiesAreDeclaredAsync(string rawJson)
    {
        var document = await LoadSnapshotAsync();
        var declared = document["components"]!["schemas"]!["Problem"]!["properties"]!.AsObject()
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        var actual = JsonNode.Parse(rawJson)!.AsObject().Select(pair => pair.Key);

        Assert.All(actual, name => Assert.Contains(name, declared));
    }

    private static async Task<JsonNode> LoadSnapshotAsync()
    {
        var path = Path.Combine(RepositoryRoot(), SnapshotRelativePath);
        return JsonNode.Parse(await File.ReadAllTextAsync(path))!;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RadPlanStudio.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate RadPlanStudio.slnx above the test output directory.");
    }
}
