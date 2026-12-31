namespace RadPlan.Contracts.Persistence;

/// <summary>
/// PostgreSQL schema names owned by the platform and the eight clinical modules. Schema names are
/// part of the database contract: modules never read or write another module's schema directly
/// (architecture §2.1 and §19.3). Clinical tables are added by their owning features.
/// </summary>
public static class ModuleSchemas
{
    public const string Platform = "platform";

    /// <summary>
    /// Tamper-evident clinical audit trail schema (T1.5.3). Provisioned by its own migration; the
    /// <c>audit.audit_events</c> table is append-only (guard trigger) and owned by
    /// <c>RadPlan.Audit</c>.
    /// </summary>
    public const string Audit = "audit";

    public const string Patient = "patient";
    public const string Imaging = "imaging";
    public const string Structures = "structures";
    public const string Planning = "planning";
    public const string Dose = "dose";
    public const string Approval = "approval";
    public const string Interoperability = "interoperability";
    public const string Workspace = "workspace";

    /// <summary>Every schema provisioned by the initial persistence migration.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Platform,
        Patient,
        Imaging,
        Structures,
        Planning,
        Dose,
        Approval,
        Interoperability,
        Workspace,
    ];
}
