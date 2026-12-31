using System.Net;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomWeb.Tests;

public sealed class DicomWebRetryPolicyTests
{
    [Fact]
    public async Task Returns_value_without_retrying_on_success()
    {
        var attempts = 0;
        var result = await DicomWebRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                return Task.FromResult(42);
            },
            maxRetries: 3,
            delay: TimeSpan.Zero);

        Assert.Equal(42, result);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Retries_transient_failures_then_succeeds()
    {
        var attempts = 0;
        var result = await DicomWebRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new HttpRequestException("temporary failure");
                }

                return Task.FromResult("ok");
            },
            maxRetries: 3,
            delay: TimeSpan.Zero);

        Assert.Equal("ok", result);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Retries_transient_exception_from_http_status()
    {
        var attempts = 0;
        var result = await DicomWebRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                if (attempts < 2)
                {
                    throw new ConnectorTransientException($"DICOMweb server returned transient HTTP {(int)HttpStatusCode.ServiceUnavailable}.");
                }

                return Task.FromResult("recovered");
            },
            maxRetries: 3,
            delay: TimeSpan.Zero);

        Assert.Equal("recovered", result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Surfaces_typed_transient_exception_after_exhausting_retries()
    {
        var attempts = 0;
        var exception = await Assert.ThrowsAsync<ConnectorTransientException>(() => DicomWebRetryPolicy.ExecuteAsync<int>(
            _ =>
            {
                attempts++;
                throw new HttpRequestException("still down");
            },
            maxRetries: 2,
            delay: TimeSpan.Zero));

        Assert.Equal(3, attempts);
        Assert.Contains("2 retries", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Does_not_retry_non_transient_failures()
    {
        var attempts = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => DicomWebRetryPolicy.ExecuteAsync<int>(
            _ =>
            {
                attempts++;
                throw new InvalidOperationException("not transient");
            },
            maxRetries: 5,
            delay: TimeSpan.Zero));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Treats_aggregate_exception_as_transient()
    {
        var attempts = 0;
        var result = await DicomWebRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                if (attempts < 2)
                {
                    throw new AggregateException(new HttpRequestException("down"));
                }

                return Task.FromResult("ok");
            },
            maxRetries: 3,
            delay: TimeSpan.Zero);

        Assert.Equal("ok", result);
        Assert.Equal(2, attempts);
    }
}
