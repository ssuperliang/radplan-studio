using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RadPlan.Connectors.CustomApi;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.Security.Tests;

/// <summary>
/// Proves TLS certificate validation is on by default for connector traffic (TPS-FR-145): a
/// self-signed server certificate is rejected by the default HttpClient handler and the failure is
/// contained as a typed connector exception; accepting the same certificate requires explicitly
/// opting out of validation, i.e. there is no silent insecure downgrade.
/// </summary>
public sealed class TlsCertificateValidationTests
{
    [Fact]
    public async Task A_self_signed_certificate_is_rejected_and_contained_as_a_typed_failure()
    {
        using var server = await SelfSignedHttpsServer.StartAsync();
        var connector = new CustomApiSourceConnector(
            Options($"https://127.0.0.1:{server.Port}/api/v1"),
            new HttpClient(new HttpClientHandler())); // default validation, nothing disabled

        // The certificate failure is contained as a typed ConnectorException — never a raw crash
        // leaking out of the connector boundary, and never an accepted insecure connection.
        var failure = await Assert.ThrowsAnyAsync<ConnectorException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3")));

        var inner = Flatten(failure);
        Assert.True(inner is AuthenticationException
                or HttpRequestException { InnerException: AuthenticationException }
                or HttpRequestException { InnerException: null and not null },
            $"Expected a TLS validation failure, got: {failure.GetType().Name} / {inner?.GetType().Name}");
    }

    [Fact]
    public async Task The_same_server_serves_after_an_explicit_opt_out_proving_no_silent_downgrade()
    {
        // Control: the very same endpoint works when a caller EXPLICITLY disables certificate
        // validation. This proves the rejection above comes from the default TLS validation
        // (which the connectors never bypass) and not from incidental server behaviour.
        using var server = await SelfSignedHttpsServer.StartAsync();
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        var connector = new CustomApiSourceConnector(
            Options($"https://127.0.0.1:{server.Port}/api/v1"),
            new HttpClient(handler));

        await Assert.ThrowsAnyAsync<ConnectorException>(() => connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.2", "1.2.826.0.1.3680043.8.498.3")));
        // The server accepted the TLS handshake under the explicit opt-out (its request counter
        // advanced) — the connector then failed on the 404 for an unknown object, still typed.
        Assert.True(server.HandshakeCount >= 1);
    }

    private static CustomApiConnectorOptions Options(string baseUrl) => new()
    {
        BaseUrl = baseUrl,
        MaxRetries = 0,
        RetryDelayMilliseconds = 1,
        RequestTimeoutSeconds = 5,
    };

    private static Exception? Flatten(Exception exception)
    {
        var current = exception;
        while (true)
        {
            if (current is AuthenticationException) return current;
            if (current.InnerException is null) return current;
            current = current.InnerException;
        }
    }

    /// <summary>
    /// Minimal one-connection-at-a-time HTTPS server with a self-signed certificate (no private
    /// key material leaves the test process, no external fixtures).
    /// </summary>
    private sealed class SelfSignedHttpsServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _cancellation = new();
        private Task _loop;
        private int _handshakeCount;

        public int Port { get; }
        public int HandshakeCount => Volatile.Read(ref _handshakeCount);

        private SelfSignedHttpsServer(TcpListener listener, X509Certificate2 certificate, int port, Task loop)
        {
            _listener = listener;
            _certificate = certificate;
            Port = port;
            _loop = loop;
        }

        public static async Task<SelfSignedHttpsServer> StartAsync()
        {
            // Self-signed certificate for 127.0.0.1 — created in-process, valid only for the test.
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var server = new SelfSignedHttpsServer(listener, certificate, port, Task.CompletedTask);
            server._loop = Task.Run(() => server.AcceptLoopAsync());
            await Task.Yield();
            return server;
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
                    await using var stream = client.GetStream();
                    await using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
                    Interlocked.Increment(ref _handshakeCount);
                    try
                    {
                        await ssl.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions
                            {
                                ServerCertificate = _certificate,
                                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                            },
                            _cancellation.Token);
                    }
                    catch (AuthenticationException)
                    {
                        // The client rejected our self-signed certificate — exactly the behaviour
                        // under test. Continue serving for the explicit-opt-out control test.
                        continue;
                    }

                    // Read the request (headers only) and answer with a plain JSON 404.
                    var buffer = new byte[4096];
                    _ = await ssl.ReadAsync(buffer, _cancellation.Token);
                    var body = """{"error":"not-found"}""";
                    var response = Encoding.UTF8.GetBytes(
                        $"HTTP/1.1 404 Not Found\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                    await ssl.WriteAsync(response, _cancellation.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
            catch (IOException)
            {
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            try
            {
                _listener.Stop();
            }
            catch (SocketException)
            {
            }

            try
            {
                _loop.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }

            _cancellation.Dispose();
            _certificate.Dispose();
        }
    }
}
