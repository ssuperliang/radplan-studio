using System.Net;
using System.Text;

namespace RadPlan.Connectors.DicomWeb.Tests;

/// <summary>
/// In-process HTTP handler used as the DICOMweb test oracle. Each test installs a
/// <see cref="Router"/> that inspects the request and returns a canned response; the handler also
/// records requests and the last <c>Authorization</c> header so auth behaviour can be asserted.
/// </summary>
internal sealed class TestDicomWebHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Router { get; set; } =
        _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public List<HttpRequestMessage> Requests { get; } = [];

    public string? LastAuthorization { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        LastAuthorization = request.Headers.Authorization?.ToString();
        return await Router(request).ConfigureAwait(false);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, DicomWebConformance.DicomJsonMediaType),
    };

    public static HttpResponseMessage Dicom(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
        {
            Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(DicomWebConformance.DicomMediaType) },
        },
    };
}
