namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>Base type for all connector failures. Never constructed directly.</summary>
public abstract class ConnectorException : Exception
{
    protected ConnectorException(string message) : base(message)
    {
    }

    protected ConnectorException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// The connector configuration is invalid or unsafe (for example a plaintext endpoint without an
/// explicit insecure opt-in). Thrown at construction/configuration time, before any transfer.
/// </summary>
public sealed class ConnectorConfigurationException : ConnectorException
{
    public ConnectorConfigurationException(string message) : base(message)
    {
    }
}

/// <summary>
/// The connector does not support the requested operation (capability mismatch). Callers branch on
/// the type, never on <see cref="Exception.Message"/> content (F2.1 review fix F3 pattern).
/// </summary>
public sealed class ConnectorNotSupportedException : ConnectorException
{
    public ConnectorNotSupportedException(string message) : base(message)
    {
    }
}

/// <summary>The operation exceeded the configured timeout.</summary>
public sealed class ConnectorTimeoutException : ConnectorException
{
    public ConnectorTimeoutException(string message) : base(message)
    {
    }

    public ConnectorTimeoutException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Authentication/authorization to the remote source failed or is not configured.</summary>
public sealed class ConnectorAuthenticationException : ConnectorException
{
    public ConnectorAuthenticationException(string message) : base(message)
    {
    }

    public ConnectorAuthenticationException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// A transient failure that may succeed on retry (network error, remote busy, 5xx, DIMSE A-bort).
/// The connector's retry policy consumes these; only after exhausting retries does it surface the
/// failure to the caller.
/// </summary>
public sealed class ConnectorTransientException : ConnectorException
{
    public ConnectorTransientException(string message) : base(message)
    {
    }

    public ConnectorTransientException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// The same SOP Instance UID was observed with differing bytes. The connector flags the collision
/// and never silently overwrites (architecture v0.3 §4.1: "flag UID collisions with differing
/// bytes").
/// </summary>
public sealed class ConnectorUidCollisionException : ConnectorException
{
    /// <summary>The SOP Instance UID in collision (an opaque UID, not PHI).</summary>
    public string SopInstanceUid { get; }

    public ConnectorUidCollisionException(string sopInstanceUid, string message)
        : base(message) => SopInstanceUid = sopInstanceUid;
}

/// <summary>The requested source object could not be found (discover/query first).</summary>
public sealed class ConnectorNotFoundException : ConnectorException
{
    public ConnectorNotFoundException(string message) : base(message)
    {
    }
}

/// <summary>
/// A content hash changed between discovery and retrieval, or otherwise failed integrity
/// verification. The connector fails closed rather than returning unverified bytes.
/// </summary>
public sealed class ConnectorIntegrityException : ConnectorException
{
    public ConnectorIntegrityException(string message) : base(message)
    {
    }
}

/// <summary>
/// A non-transient, non-authentication failure from the remote source (for example a 4xx client
/// error that will not succeed on retry). Callers branch on the type, never on message content.
/// </summary>
public sealed class ConnectorFailureException : ConnectorException
{
    public ConnectorFailureException(string message) : base(message)
    {
    }

    public ConnectorFailureException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
