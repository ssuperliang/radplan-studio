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
    public async Task Verify_queries_instance_presence_via_qido_and_reports_absent_objects()
    {
        var handler = new TestDicomWebHandler
        {
            Router = request =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri.Contains("SOPInstanceUID=1.2.3.9.1", StringComparison.Ordinal))
                {
                    return Task.FromResult(TestDicomWebHandler.Json(
                        HttpStatusCode.OK,
                        DicomWebTestFixture.ToJsonArray(
                        [
                            DicomWebTestFixture.CreateImageDataset(
                                DicomWebTestFixture.CtSopClass, "1.2.3.9.1", "1.2.3.9", "1.2.3.9.7", "CT"),
                        ])));
                }

                if (uri.Contains("/studies/1.2.3.9/series/1.2.3.9.8/instances", StringComparison.Ordinal))
                {
                    return Task.FromResult(TestDicomWebHandler.Json(HttpStatusCode.OK, "[]"));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            },
        };

        var connector = ConnectorTo(handler);
        var result = await connector.VerifyTransferAsync(new TransferVerificationRequest(
        [
            new TransferObjectKey("obj-1", "1.2.3.9", "1.2.3.9.7", "1.2.3.9.1"),
            new TransferObjectKey("obj-2", "1.2.3.9", "1.2.3.9.8", "1.2.3.9.2"),
        ]));

        Assert.Equal(["obj-1"], result.PresentSourceIds);
        Assert.Equal(["obj-2"], result.AbsentSourceIds);
        Assert.False(string.IsNullOrWhiteSpace(result.VerificationId));
        Assert.Contains(handler.Requests, request =>
            request.RequestUri!.AbsolutePath.EndsWith("/studies/1.2.3.9/series/1.2.3.9.7/instances", StringComparison.Ordinal)
            && request.RequestUri.Query.Contains("SOPInstanceUID=1.2.3.9.1", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "dicomweb.verification_absent");
    }

    [Fact]
    public async Task Verify_treats_404_and_missing_identity_as_absent_and_surfaces_transient_failures()
    {
        var handler = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
        };

        var connector = ConnectorTo(handler);
        var result = await connector.VerifyTransferAsync(new TransferVerificationRequest(
        [
            new TransferObjectKey("obj-1", "1.2.3.10", "1.2.3.10.7", "1.2.3.10.1"),
            new TransferObjectKey("obj-2", "", "1.2.3.10.7", "1.2.3.10.2"),
        ]));

        Assert.Empty(result.PresentSourceIds);
        Assert.Equal(["obj-1", "obj-2"], result.AbsentSourceIds);
        Assert.Single(handler.Requests); // the incomplete key never reaches the network
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "dicomweb.verification_key_incomplete");

        // A destination that cannot be asked surfaces a typed failure (reconciliation must not
        // interpret it as "absent" and fail the transfer, nor as "present" and deliver it).
        var failing = new TestDicomWebHandler
        {
            Router = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
        };
        var failingConnector = ConnectorTo(failing, maxRetries: 1);
        await Assert.ThrowsAsync<ConnectorTransientException>(() => failingConnector.VerifyTransferAsync(
            new TransferVerificationRequest([new TransferObjectKey("obj-1", "1.2.3.10", "1.2.3.10.7", "1.2.3.10.1")])));
        Assert.Equal(2, failing.Requests.Count);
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
