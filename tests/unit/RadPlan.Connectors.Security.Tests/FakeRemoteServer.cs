namespace RadPlan.Connectors.Security.Tests;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RadPlan.Connectors.CustomApi;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// In-process fake remote for the security containment tests: an <see cref="HttpMessageHandler"/>
/// with persistent hostile responses (429 storms), one-shot gates (hung servers) and object
/// overrides. Mirrors the adapter-test fake but is self-contained so the security project has no
/// dependency on another test project.
/// </summary>
public sealed class FakeRemoteServer : HttpMessageHandler
{
    private readonly Dictionary<string, object> _objects = new(StringComparer.Ordinal);
    private readonly List<HttpStatusCode> _stormStatuses = [];
    private readonly Dictionary<string, HttpResponseMessage> _overrides = new(StringComparer.Ordinal);
    private readonly Queue<TaskCompletionSource> _releaseGates = [];
    private readonly List<HttpRequestMessage> _requests = [];
    private int _requestCount;

    public int RequestCount => Volatile.Read(ref _requestCount);

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>
    /// Persistent hostile response status recycled forever. A fresh response message is minted per
    /// attempt because the connector disposes each response it consumes.
    /// </summary>
    public void EnqueuePersistent(HttpResponseMessage response)
    {
        _stormStatuses.Add(response.StatusCode);
        response.Dispose();
    }

    public void OverrideResponse(string pathSuffix, HttpResponseMessage response) => _overrides[pathSuffix] = response;

    /// <summary>Delays the next response until released (timeout tests).</summary>
    public TaskCompletionSource GateNextResponse()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _releaseGates.Enqueue(gate);
        return gate;
    }

    /// <summary>Serves a manifest for one SOP Instance UID.</summary>
    public void SetObject(string sopInstanceUid, CustomApiObjectManifest manifest) => _objects[sopInstanceUid] = manifest;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requestCount);
        _requests.Add(request);

        if (_releaseGates.TryDequeue(out var gate))
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (_stormStatuses.Count > 0)
        {
            // Persistent storm: recycle the queued hostile statuses forever (fresh message each time).
            return new HttpResponseMessage(_stormStatuses[_requests.Count % _stormStatuses.Count]);
        }

        var path = request.RequestUri!.AbsolutePath;
        foreach (var (suffix, overridden) in _overrides)
        {
            if (path.EndsWith(suffix, StringComparison.Ordinal))
            {
                return overridden;
            }
        }

        var sopUid = Uri.UnescapeDataString(Path.GetFileName(path.TrimEnd('/')));
        if (path.EndsWith("/objects", StringComparison.Ordinal))
        {
            return Json(_objects.Keys.Select(key => new { sopInstanceUid = key }).ToList());
        }

        if (_objects.TryGetValue(sopUid, out var manifest))
        {
            return Json(manifest);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public static byte[] Payload(byte seed) => Encoding.UTF8.GetBytes($"payload-{seed:X2}").Concat([seed]).ToArray();

    public static CustomApiObjectManifest Manifest(
        string sopUid,
        string seriesUid,
        string studyUid,
        string frameOfReferenceUid,
        byte[] payload,
        string modality = "CT",
        string patientIdentifier = "EXT-PID-0001",
        string patientIssuer = "EXT-ISSUER",
        bool includeChecksum = true,
        string? checksumOverride = null) => new()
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
        ReferencedSopInstanceUids = [],
        ContentBase64 = Convert.ToBase64String(payload),
        ChecksumSha256 = checksumOverride
            ?? (includeChecksum ? Convert.ToHexStringLower(SHA256.HashData(payload)) : null),
    };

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

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Encoding.UTF8,
            "application/json"),
    };
}
