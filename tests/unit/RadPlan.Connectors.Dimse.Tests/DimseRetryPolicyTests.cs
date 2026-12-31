using FellowOakDicom.Network;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.Dimse.Tests;

public sealed class DimseRetryPolicyTests
{
    [Fact]
    public async Task Returns_value_without_retrying_on_success()
    {
        var attempts = 0;
        var result = await DimseRetryPolicy.ExecuteAsync(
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
        var result = await DimseRetryPolicy.ExecuteAsync(
            _ =>
            {
                attempts++;
                if (attempts < 3)
                {
                    throw new DicomNetworkException("temporary failure");
                }

                return Task.FromResult("ok");
            },
            maxRetries: 3,
            delay: TimeSpan.Zero);

        Assert.Equal("ok", result);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Surfaces_typed_transient_exception_after_exhausting_retries()
    {
        var attempts = 0;
        var exception = await Assert.ThrowsAsync<ConnectorTransientException>(() => DimseRetryPolicy.ExecuteAsync<int>(
            _ =>
            {
                attempts++;
                throw new DicomNetworkException("still down");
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => DimseRetryPolicy.ExecuteAsync<int>(
            _ =>
            {
                attempts++;
                throw new InvalidOperationException("not transient");
            },
            maxRetries: 5,
            delay: TimeSpan.Zero));

        Assert.Equal(1, attempts);
    }
}
