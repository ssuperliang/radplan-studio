namespace RadPlan.Connectors.CustomApi.Tests;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// In-process fake custom API server for the adapter tests: an <see cref="HttpMessageHandler"/>
/// serving JSON manifests, capturing every request (method, path, auth headers) so assertions can
/// verify protocol behaviour without network access.
/// </summary>
public sealed class FakeCustomApiServer : HttpMessageHandler
{
    public const string BaseUrl = "https://rhis.test.example/api/v1";

    private readonly Dictionary<string, CustomApiObjectManifest> _objects;
    private readonly Dictionary<string, HttpResponseMessage> _overrides = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);
    private readonly Queue<HttpResponseMessage> _sequence = new();
    private readonly List<HttpRequestMessage> _requests = [];
    private readonly Queue<TaskCompletionSource> _releaseGates = [];

    public FakeCustomApiServer(IReadOnlyDictionary<string, CustomApiObjectManifest>? objects = null)
    {
        _objects = objects is null
            ? []
            : new Dictionary<string, CustomApiObjectManifest>(objects, StringComparer.Ordinal);
    }

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>Forces the next <paramref name="count"/> responses to be the given response.</summary>
    public void EnqueueResponse(params HttpResponseMessage[] responses)
    {
        foreach (var response in responses)
        {
            _sequence.Enqueue(response);
        }
    }

    /// <summary>Overrides the response for one path suffix (e.g. <c>/status</c>, <c>/objects/X</c>).</summary>
    public void OverrideResponse(string pathSuffix, HttpResponseMessage response) => _overrides[pathSuffix] = response;

    /// <summary>Serves raw payload bytes for a blob path suffix.</summary>
    public void SetBlob(string pathSuffix, byte[] bytes) => _blobs[pathSuffix] = bytes;

    /// <summary>Delays the next response until released (timeout tests).</summary>
    public TaskCompletionSource GateNextResponse()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _releaseGates.Enqueue(gate);
        return gate;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requests.Add(request);

        if (_releaseGates.TryDequeue(out var gate))
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (_sequence.TryDequeue(out var sequenced))
        {
            return sequenced;
        }

        var path = request.RequestUri!.AbsolutePath;
        foreach (var (suffix, overridden) in _overrides)
        {
            if (path.EndsWith(suffix, StringComparison.Ordinal))
            {
                return overridden;
            }
        }

        foreach (var (suffix, bytes) in _blobs)
        {
            if (path.EndsWith(suffix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                };
            }
        }

        if (path.EndsWith("/status", StringComparison.Ordinal))
        {
            return Json(new { status = "ok" });
        }

        if (path.EndsWith("/objects", StringComparison.Ordinal))
        {
            return Json(_objects.Values.ToList());
        }

        var sopUid = Uri.UnescapeDataString(Path.GetFileName(path.TrimEnd('/')));
        if (_objects.TryGetValue(sopUid, out var manifest))
        {
            return Json(manifest);
        }

        return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
    }

    /// <summary>Payload bytes for a manifest (deterministic pseudo-random content).</summary>
    public static byte[] Payload(byte seed) => Encoding.UTF8.GetBytes($"payload-{seed:X2}").Concat([seed]).ToArray();

    /// <summary>Lowercase hex SHA-256 of the payload.</summary>
    public static string ChecksumOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Serialises a manifest exactly like the adapter parses it.</summary>
    public static string Serialize(CustomApiObjectManifest manifest) =>
        JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static CustomApiObjectManifest Manifest(
        string sopUid,
        string seriesUid,
        string studyUid,
        string frameOfReferenceUid,
        byte[] payload,
        string modality = "CT",
        string patientIdentifier = "EXT-PID-0001",
        string patientIssuer = "EXT-ISSUER",
        IReadOnlyList<string>? referenced = null,
        bool includeChecksum = true) => new()
    {
        PatientIdentifier = patientIdentifier,
        PatientIdentifierIssuer = patientIssuer,
        PatientName = "Test^External",
        PatientBirthDate = "19700101",
        PatientSex = "M",
        StudyInstanceUid = studyUid,
        SeriesInstanceUid = seriesUid,
        StudyDate = "20270101",
        SopInstanceUid = sopUid,
        SopClassUid = "1.2.840.10008.5.1.4.1.1.2",
        Modality = modality,
        TransferSyntaxUid = "1.2.840.10008.1.2.1",
        InstanceNumber = "1",
        FrameOfReferenceUid = frameOfReferenceUid,
        ReferencedSopInstanceUids = referenced ?? [],
        ContentBase64 = Convert.ToBase64String(payload),
        ChecksumSha256 = includeChecksum ? ChecksumOf(payload) : null,
    };

    private static HttpResponseMessage Json(object body)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json"),
        };
        return response;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var gate in _releaseGates)
            {
                gate.TrySetCanceled();
            }
        }

        base.Dispose(disposing);
    }
}

/// <summary>Test doubles for the shared contract types used above.</summary>
public static class CustomApiTestConformance
{
    /// <summary>Connector provenance the tests assert against (mirrors the adapter's declaration).</summary>
    public static ConnectorProvenance Provenance { get; } =
        new("RadPlan.Connectors.CustomApi", "1.0.0", ConnectorSdkContracts.Version, SourceKind.CustomApi);
}
