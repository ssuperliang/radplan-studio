namespace RadPlan.Persistence.Tests;

using RadPlan.Persistence.Clinical;
using Xunit;

/// <summary>
/// T2.3.3 capability rules (pure): the pre-flight check matrix over a recorded profile —
/// operation flags, SOP class membership and transfer-syntax membership. Refusal codes are
/// stable identifiers callers branch on (TPS-FR-144).
/// </summary>
public sealed class InteropCapabilityRulesTests
{
    private static ConnectorCapabilityProfileRecord Profile(
        bool query = true,
        bool retrieve = true,
        bool store = false,
        bool push = false,
        IReadOnlyList<string>? sopClasses = null,
        IReadOnlyList<string>? transferSyntaxes = null) => new()
    {
        ProfileId = Guid.NewGuid(),
        SourceKind = "dicomweb",
        SourceLabel = "site-pacs",
        SdkVersion = "1.0.0",
        AdapterName = "adapter",
        AdapterVersion = "1.0.0",
        SupportsQuery = query,
        SupportsRetrieve = retrieve,
        SupportsStore = store,
        SupportsPush = push,
        SupportedSopClasses = sopClasses is null
            ? ["1.2.840.10008.5.1.4.1.1.2"]
            : sopClasses.ToList(),
        SupportedTransferSyntaxes = transferSyntaxes is null
            ? ["1.2.840.10008.1.2.1"]
            : transferSyntaxes.ToList(),
        Protocols = ["QIDO-RS", "WADO-RS"],
    };

    [Fact]
    public void Declared_operations_pass_pre_flight()
    {
        var profile = Profile();
        Assert.True(InteropCapabilityRules.Check(profile, InteropCapabilityOperation.Query).Allowed);
        Assert.True(InteropCapabilityRules.Check(profile, InteropCapabilityOperation.Retrieve).Allowed);
        Assert.True(InteropCapabilityRules.Check(profile, InteropCapabilityOperation.Discover).Allowed);
    }

    [Fact]
    public void Undeclared_operations_are_refused_with_stable_codes()
    {
        var profile = Profile();
        var (pushAllowed, pushCode, _) = InteropCapabilityRules.Check(profile, InteropCapabilityOperation.Push);
        Assert.False(pushAllowed);
        Assert.Equal(InteropCapabilityRules.OperationUnsupported, pushCode);

        var (storeAllowed, storeCode, _) = InteropCapabilityRules.Check(profile, InteropCapabilityOperation.Store);
        Assert.False(storeAllowed);
        Assert.Equal(InteropCapabilityRules.OperationUnsupported, storeCode);

        var queryless = Profile(query: false);
        var (queryAllowed, queryCode, _) = InteropCapabilityRules.Check(queryless, InteropCapabilityOperation.Query);
        Assert.False(queryAllowed);
        Assert.Equal(InteropCapabilityRules.OperationUnsupported, queryCode);
    }

    [Fact]
    public void Undeclared_sop_class_is_refused_before_transfer()
    {
        var profile = Profile();
        var (allowed, code, _) = InteropCapabilityRules.Check(
            profile, InteropCapabilityOperation.Retrieve, sopClassUid: "1.2.840.10008.5.1.4.1.1.999");
        Assert.False(allowed);
        Assert.Equal(InteropCapabilityRules.SopClassUnsupported, code);

        var (declaredAllowed, declaredCode, _) = InteropCapabilityRules.Check(
            profile, InteropCapabilityOperation.Retrieve, sopClassUid: "1.2.840.10008.5.1.4.1.1.2");
        Assert.True(declaredAllowed);
        Assert.Null(declaredCode);
    }

    [Fact]
    public void Undeclared_transfer_syntax_is_refused_before_transfer()
    {
        var profile = Profile();
        var (allowed, code, _) = InteropCapabilityRules.Check(
            profile, InteropCapabilityOperation.Retrieve, transferSyntaxUid: "1.2.840.10008.1.2.2");
        Assert.False(allowed);
        Assert.Equal(InteropCapabilityRules.TransferSyntaxUnsupported, code);
    }

    [Fact]
    public void Empty_sop_class_list_places_no_constraint()
    {
        var profile = Profile(sopClasses: []);
        var (allowed, code, _) = InteropCapabilityRules.Check(
            profile, InteropCapabilityOperation.Retrieve, sopClassUid: "1.2.840.10008.5.1.4.1.1.999");
        Assert.True(allowed);
        Assert.Null(code);
    }
}
