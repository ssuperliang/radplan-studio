namespace RadPlan.Connectors.CustomApi;

using System.Net.Sockets;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Retry policy for custom API HTTP operations. Retries only transient failures (network errors,
/// HTTP 408/429/5xx surfaced as <see cref="ConnectorTransientException"/>) with bounded attempts
/// and backoff; non-transient failures and caller cancellation propagate immediately. Timeouts are
/// NOT retried: a hung remote surfaces as a typed <see cref="ConnectorTimeoutException"/> within
/// the configured budget, so a hostile remote cannot multiply the budget via retries.
/// Mirrors the DICOMweb/DIMSE retry contracts so every connector behaves the same at the boundary.
/// </summary>
public static class CustomApiRetryPolicy
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        int maxRetries,
        TimeSpan delay,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        Exception? last = null;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                return await operation(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                last = ex;
                if (attempt == maxRetries)
                {
                    break;
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new ConnectorTransientException(
            $"Custom API operation failed after {maxRetries} retries.", last!);
    }

    private static bool IsTransient(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            return aggregate.InnerExceptions.Any(IsTransient);
        }

        return exception is ConnectorTransientException
            or HttpRequestException
            or IOException
            or SocketException
            or TimeoutException
            or TaskCanceledException;
    }
}
