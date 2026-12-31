using System.Net.Sockets;
using FellowOakDicom.Network;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.Dimse;

/// <summary>
/// Retry policy for DIMSE operations. Retries only transient failures (network errors, association
/// rejection/abort, timeouts) with bounded attempts and backoff; non-transient failures and caller
/// cancellation propagate immediately. After exhausting retries it surfaces a typed
/// <see cref="ConnectorTransientException"/> so callers can branch without string-matching.
/// </summary>
public static class DimseRetryPolicy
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
            $"DIMSE operation failed after {maxRetries} retries.", last!);
    }

    private static bool IsTransient(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            return aggregate.InnerExceptions.Any(IsTransient);
        }

        return exception is DicomNetworkException
            or DicomAssociationRejectedException
            or DicomAssociationAbortedException
            or SocketException
            or IOException
            or TimeoutException;
    }
}
