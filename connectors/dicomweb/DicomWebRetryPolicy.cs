using System.Net.Sockets;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomWeb;

/// <summary>
/// Retry policy for DICOMweb HTTP operations. Retries only transient failures (network errors,
/// HTTP 408/429/5xx surfaced as <see cref="ConnectorTransientException"/>, timeouts) with bounded
/// attempts and backoff; non-transient failures and caller cancellation propagate immediately.
/// After exhausting retries it surfaces a typed <see cref="ConnectorTransientException"/>.
/// </summary>
public static class DicomWebRetryPolicy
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
            $"DICOMweb operation failed after {maxRetries} retries.", last!);
    }

    /// <summary>
    /// True for transient HTTP/network failures that may succeed on retry. An aggregate exception is
    /// transient when any of its inner exceptions is transient (HttpClient can wrap socket/connect
    /// failures in an aggregate).
    /// </summary>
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
