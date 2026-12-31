using System.Net;
using System.Text;
using FellowOakDicom;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomWeb.Tests;

public sealed class DicomWebSourceConnectorTests
{
    private static DicomWebSourceConnector ConnectorTo(TestDicomWebHandler handler, int maxRetries = 0) => new(
        new DicomWebConnectorOptions
        {
            BaseUrl = "http://localhost/dicomweb",
            MaxRetries = maxRetries,
            RetryDelayMilliseconds = 0,
        },
        new HttpClient(handler));

    [Fact]
    public async Task Query_returns_study_level_summaries_from_qido_rs()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(TestDicomWebHandler.Json(
                HttpStatusCode.OK,
                DicomWebTestFixture.ToJsonArray(
                [
                    DicomWebTestFixture.CreateImageDataset(DicomWebTestFixture.CtSopClass, "1.2.3.4.1", "1.2.3.4", "1.2.3.4.5", "CT"),
                    DicomWebTestFixture.CreateImageDataset(DicomWebTestFixture.MrSopClass, "1.2.3.4.2", "1.2.3.4", "1.2.3.4.6", "MR"),
                ]))),
        };

        var connector = ConnectorTo(handler);
        var summaries = new List<DicomObjectSummary>();
        await foreach (var summary in connector.QueryAsync(new SourceQuery()))
        {
            summaries.Add(summary);
        }

        Assert.Equal(2, summaries.Count);
        Assert.Contains(summaries, summary => summary.Modality == "CT");
        Assert.Contains(summaries, summary => summary.Modality == "MR");
        Assert.Contains(handler.Requests, request => request.RequestUri!.AbsolutePath.EndsWith("/studies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fetch_retrieves_instance_bytes_and_header_from_wado_rs()
    {
        var dataset = DicomWebTestFixture.CreateImageDataset(DicomWebTestFixture.CtSopClass, "1.2.3.5.1", "1.2.3.5", "1.2.3.5.6", "CT");
        var bytes = DicomWebTestFixture.Serialize(dataset);

        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(TestDicomWebHandler.Dicom(bytes)),
        };

        var connector = ConnectorTo(handler);
        var result = await connector.FetchAsync(new DicomFetchRequest("1.2.3.5", "1.2.3.5.6", "1.2.3.5.1"));

        Assert.Equal("1.2.3.5.1", result.Header.SopInstanceUid);
        Assert.Equal("CT", result.Header.Modality);
        Assert.Equal(bytes, result.Bytes);
        Assert.False(string.IsNullOrWhiteSpace(result.Header.ChecksumSha256));
    }

    [Fact]
    public async Task Import_pushes_instances_via_stow_rs_and_reports_accepted()
    {
        const string sopUid = "1.2.3.6.1";
        var dataset = DicomWebTestFixture.CreateImageDataset(DicomWebTestFixture.CtSopClass, sopUid, "1.2.3.6", "1.2.3.6.7", "CT");
        var bytes = DicomWebTestFixture.Serialize(dataset);

        var handler = new TestDicomWebHandler
        {
            Router = async request =>
            {
                var body = await request.Content!.ReadAsByteArrayAsync();
                var bodyText = Encoding.ASCII.GetString(body);
                var stored = bodyText.Contains(sopUid, StringComparison.Ordinal)
                    ? new[] { DicomWebTestFixture.CreateStowResponse(sopUid) }
                    : [];
                return TestDicomWebHandler.Json(HttpStatusCode.OK, DicomWebTestFixture.ToJsonArray(stored));
            },
        };

        var connector = ConnectorTo(handler);
        var result = await connector.ImportAsync(new DicomImportRequest([new DicomImportPayload("payload-1", bytes)]));

        Assert.Contains("payload-1", result.AcceptedSourceIds);
        Assert.Empty(result.RejectedSourceIds);

        var post = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal("multipart/related", post.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(DicomWebConformance.DicomMediaType, post.Content.Headers.ContentType.Parameters.Single(parameter => parameter.Name == "type").Value);
    }

    [Fact]
    public async Task Applies_bearer_authorization_header()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(TestDicomWebHandler.Json(HttpStatusCode.OK, "[]")),
        };

        var connector = new DicomWebSourceConnector(
            new DicomWebConnectorOptions { BaseUrl = "http://localhost/dicomweb", BearerToken = "secret-token" },
            new HttpClient(handler));

        await foreach (var _ in connector.QueryAsync(new SourceQuery()))
        {
        }

        Assert.Equal("Bearer secret-token", handler.LastAuthorization);
    }

    [Fact]
    public async Task Fetch_without_series_or_instance_uid_is_rejected_up_front()
    {
        var connector = ConnectorTo(new TestDicomWebHandler());

        await Assert.ThrowsAsync<ConnectorNotSupportedException>(
            () => connector.FetchAsync(new DicomFetchRequest("1.2.3.5")));
    }

    [Fact]
    public async Task Http_404_maps_to_connector_not_found()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
        };

        var connector = ConnectorTo(handler);
        await Assert.ThrowsAsync<ConnectorNotFoundException>(
            () => connector.FetchAsync(new DicomFetchRequest("1.2.3.5", "1.2.3.5.6", "1.2.3.5.1")));
    }

    [Fact]
    public async Task Http_401_maps_to_connector_authentication_exception()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)),
        };

        var connector = ConnectorTo(handler);
        await Assert.ThrowsAsync<ConnectorAuthenticationException>(
            () => connector.FetchAsync(new DicomFetchRequest("1.2.3.5", "1.2.3.5.6", "1.2.3.5.1")));
    }

    [Fact]
    public async Task Http_500_is_retried_and_surfaces_transient_exception()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
        };

        var connector = ConnectorTo(handler, maxRetries: 1);
        await Assert.ThrowsAsync<ConnectorTransientException>(
            () => connector.FetchAsync(new DicomFetchRequest("1.2.3.5", "1.2.3.5.6", "1.2.3.5.1")));

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Status_reports_error_when_endpoint_is_unreachable()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => throw new HttpRequestException("connection refused"),
        };

        var connector = ConnectorTo(handler);
        var status = await connector.GetStatusAsync();

        Assert.Equal("Error", status.State);
        Assert.NotNull(status.Detail);
    }
}
