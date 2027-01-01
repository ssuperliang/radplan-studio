namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Version contract of the connector SDK (ADR-012). The seven-method port is the SDK surface;
/// this constant declares the contract version that surface (plus its capability/provenance
/// metadata) currently carries. Adapters declare which SDK version they were built against via
/// <see cref="ConnectorProvenance.SdkVersion"/>; the composition root rejects adapters whose
/// <b>major</b> version differs from <see cref="Version"/> (minor/patch drift is tolerated and
/// surfaced as a diagnostic). Versioning is additive: a major bump means the port or its DTOs
/// changed shape, never behaviour-only refinements.
/// <para>1.1.0 adds the optional <see cref="ITransferVerificationConnector"/> capability (the
/// seven-method port itself is unchanged): destinations that can report which pushed objects they
/// hold expose it so reconciliation derives receipts from observed destination state.</para>
/// </summary>
public static class ConnectorSdkContracts
{
    /// <summary>SDK contract version declared by this build of the connector port.</summary>
    public const string Version = "1.1.0";

    /// <summary>Parses a semantic version into (major, minor, patch); returns false when malformed.</summary>
    public static bool TryParseVersion(string? version, out int major, out int minor, out int patch)
    {
        major = 0;
        minor = 0;
        patch = 0;
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var parts = version.Trim().Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length == 0 || !part.All(char.IsAsciiDigit))
            {
                return false;
            }
        }

        if (!int.TryParse(parts[0], out major) || !int.TryParse(parts[1], out minor))
        {
            return false;
        }

        if (parts.Length == 3)
        {
            int.TryParse(parts[2], out patch);
        }

        return major >= 0 && minor >= 0 && patch >= 0;
    }

    /// <summary>True when both versions share the same major number (the SDK compatibility rule).</summary>
    public static bool IsMajorCompatible(string? left, string? right)
        => TryParseVersion(left, out var lMajor, out _, out _)
           && TryParseVersion(right, out var rMajor, out _, out _)
           && lMajor == rMajor;
}

/// <summary>
/// Source provenance declared by a connector adapter: which implementation, built against which
/// SDK version. Attached to every <see cref="SourceCapabilities"/> response so the composition
/// root and conformance kit can verify compatibility before any transfer (TPS-FR-144/147).
/// Values are deployment/assembly metadata only — never PHI.
/// </summary>
public sealed record ConnectorProvenance(
    string AdapterName,
    string AdapterVersion,
    string SdkVersion,
    SourceKind SourceKind)
{
    /// <summary>True when this provenance declares the same major SDK version as the given SDK version.</summary>
    public bool IsMajorCompatibleWith(string sdkVersion) => ConnectorSdkContracts.IsMajorCompatible(SdkVersion, sdkVersion);
}

/// <summary>Severity of a conformance diagnostic.</summary>
public enum ConnectorSdkDiagnosticSeverity
{
    /// <summary>Compatibility observation that does not block operation.</summary>
    Information,

    /// <summary>Drift the composition root should surface but may tolerate (minor/patch).</summary>
    Warning,

    /// <summary>Rule violation: the adapter must not be used until fixed.</summary>
    Error,
}

/// <summary>One conformance-check result. Codes are stable identifiers (PHI-free).</summary>
public sealed record ConnectorSdkDiagnostic(string Code, string Message, ConnectorSdkDiagnosticSeverity Severity)
{
    public override string ToString() => $"{Severity}:{Code} — {Message}";
}

/// <summary>Operations a caller can request from a source connector; guarded by capabilities.</summary>
public enum ConnectorOperation
{
    /// <summary>Enumerate available objects (folder scan / study-level QIDO).</summary>
    Discover,

    /// <summary>Server-side search by keys (C-FIND / QIDO-RS).</summary>
    Query,

    /// <summary>Retrieve one object's bytes (C-GET/C-MOVE / WADO-RS / file read).</summary>
    Retrieve,

    /// <summary>Receive objects into the local store (C-STORE SCP / local persistence).</summary>
    Store,

    /// <summary>Push objects to a remote (C-STORE SCU / STOW-RS).</summary>
    Push,
}

/// <summary>
/// Conformance kit for the connector SDK (T2.3.1). Pure functions over the contract types so any
/// adapter — shipped or third-party — can be validated without network or database access. The
/// composition root runs <see cref="ValidateProvenance"/> + <see cref="ValidateCapabilities"/>
/// before wiring an adapter; callers run <see cref="CheckOperationAllowed"/> before each operation
/// so unsupported work is rejected before transfer.
/// </summary>
public static class ConnectorSdkConformance
{
    /// <summary>Validates the provenance an adapter declares against this SDK build.</summary>
    public static IReadOnlyList<ConnectorSdkDiagnostic> ValidateProvenance(ConnectorProvenance? provenance, SourceKind expectedKind)
    {
        var diagnostics = new List<ConnectorSdkDiagnostic>();
        if (provenance is null)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.provenance_missing",
                "The adapter did not declare connector provenance; SDK compatibility cannot be verified.",
                ConnectorSdkDiagnosticSeverity.Error));
            return diagnostics;
        }

        if (string.IsNullOrWhiteSpace(provenance.AdapterName))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.adapter_name_missing",
                "Connector provenance carries no adapter name.",
                ConnectorSdkDiagnosticSeverity.Error));
        }

        if (string.IsNullOrWhiteSpace(provenance.AdapterVersion))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.adapter_version_missing",
                "Connector provenance carries no adapter version.",
                ConnectorSdkDiagnosticSeverity.Error));
        }

        if (!ConnectorSdkContracts.TryParseVersion(provenance.SdkVersion, out _, out _, out _))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.version_malformed",
                $"Connector SDK version '{provenance.SdkVersion}' is not a semantic version.",
                ConnectorSdkDiagnosticSeverity.Error));
        }
        else if (!provenance.IsMajorCompatibleWith(ConnectorSdkContracts.Version))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.major_mismatch",
                $"Adapter targets SDK {provenance.SdkVersion} but the pipeline was built against {ConnectorSdkContracts.Version}; the major version differs.",
                ConnectorSdkDiagnosticSeverity.Error));
        }
        else if (provenance.SdkVersion != ConnectorSdkContracts.Version)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.minor_drift",
                $"Adapter targets SDK {provenance.SdkVersion}; the pipeline was built against {ConnectorSdkContracts.Version}.",
                ConnectorSdkDiagnosticSeverity.Warning));
        }

        if (provenance.SourceKind != expectedKind)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.kind_mismatch",
                $"Provenance declares source kind {provenance.SourceKind} but the connector advertises {expectedKind}.",
                ConnectorSdkDiagnosticSeverity.Error));
        }

        return diagnostics;
    }

    /// <summary>Validates internal consistency of a capability declaration.</summary>
    public static IReadOnlyList<ConnectorSdkDiagnostic> ValidateCapabilities(SourceCapabilities capabilities)
    {
        var diagnostics = new List<ConnectorSdkDiagnostic>();
        if (capabilities.SupportedSopClasses is null)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.sop_classes_null",
                "SupportedSopClasses must be an empty list, never null.",
                ConnectorSdkDiagnosticSeverity.Error));
        }
        else if (capabilities.SupportedSopClasses.Count == 0
                 && (capabilities.SupportsRetrieve || capabilities.SupportsStore || capabilities.SupportsPush))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.sop_classes_empty",
                "A connector that retrieves, stores or pushes must declare the SOP classes it supports.",
                ConnectorSdkDiagnosticSeverity.Error));
        }

        if (capabilities.SupportedTransferSyntaxes is null)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.transfer_syntaxes_null",
                "SupportedTransferSyntaxes must be an empty list, never null.",
                ConnectorSdkDiagnosticSeverity.Error));
        }
        else if (capabilities.SupportedTransferSyntaxes.Count == 0
                 && (capabilities.SupportsRetrieve || capabilities.SupportsStore || capabilities.SupportsPush))
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.transfer_syntaxes_empty",
                "A connector that retrieves, stores or pushes must declare the transfer syntaxes it supports.",
                ConnectorSdkDiagnosticSeverity.Error));
        }

        if (capabilities.Protocols is null)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.protocols_null",
                "Protocols must be an empty list, never null.",
                ConnectorSdkDiagnosticSeverity.Error));
        }
        else if (capabilities.Protocols.Count == 0)
        {
            diagnostics.Add(new ConnectorSdkDiagnostic(
                "sdk.protocols_empty",
                "Capabilities carry no protocol labels; diagnostics will be harder to triage.",
                ConnectorSdkDiagnosticSeverity.Warning));
        }

        return diagnostics;
    }

    /// <summary>
    /// Pre-flight capability check: is an operation declared as supported? Returns false plus a
    /// stable diagnostic code so callers reject <b>before</b> any transfer (TPS-FR-144).
    /// </summary>
    public static bool CheckOperationAllowed(SourceCapabilities capabilities, ConnectorOperation operation, out string? blockedReason)
    {
        blockedReason = operation switch
        {
            ConnectorOperation.Discover => capabilities.SupportsRetrieve
                ? null
                : "sdk.operation_discover_unsupported",
            ConnectorOperation.Query => capabilities.SupportsQuery
                ? null
                : "sdk.operation_query_unsupported",
            ConnectorOperation.Retrieve => capabilities.SupportsRetrieve
                ? null
                : "sdk.operation_retrieve_unsupported",
            ConnectorOperation.Store => capabilities.SupportsStore
                ? null
                : "sdk.operation_store_unsupported",
            ConnectorOperation.Push => capabilities.SupportsPush
                ? null
                : "sdk.operation_push_unsupported",
            _ => "sdk.operation_unknown",
        };
        return blockedReason is null;
    }
}
