using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based oracle for patient identity reconciliation rules (T2.1.1). These tests
/// exercise the pure rule engine and always run without a database.
/// </summary>
public sealed class PatientIdentityRulesTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("HOSP A", "HOSP A")]
    public void Normalizes_issuer_values(string? input, string expected)
    {
        Assert.Equal(expected, PatientIdentityRules.NormalizeIssuer(input));
    }

    [Fact]
    public void Normalizes_identifier_and_rejects_empty()
    {
        Assert.Equal("P123", PatientIdentityRules.NormalizeIdentifier("  P123 "));
        Assert.Throws<ArgumentException>(() => PatientIdentityRules.NormalizeIdentifier("   "));
        Assert.Throws<ArgumentException>(() => PatientIdentityRules.NormalizeIdentifier(string.Empty));
    }

    [Fact]
    public void Unbound_identifier_attaches()
    {
        Assert.Equal(PatientIdentityRules.BindingDecision.Attach, PatientIdentityRules.DecideBinding(null, Guid.NewGuid()));
    }

    [Fact]
    public void Identifier_bound_to_same_patient_is_idempotent()
    {
        var patientId = Guid.NewGuid();
        Assert.Equal(PatientIdentityRules.BindingDecision.AlreadyBound, PatientIdentityRules.DecideBinding(patientId, patientId));
    }

    [Fact]
    public void Identifier_bound_to_another_patient_is_ambiguous_and_never_rebinds()
    {
        var decision = PatientIdentityRules.DecideBinding(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(PatientIdentityRules.BindingDecision.Ambiguous, decision);
    }

    [Theory]
    [InlineData(true, false, IdentityLookupOutcome.Matched)]
    [InlineData(false, true, IdentityLookupOutcome.Ambiguous)]
    [InlineData(false, false, IdentityLookupOutcome.Unmatched)]
    [InlineData(true, true, IdentityLookupOutcome.Ambiguous)]
    public void Lookup_classification_follows_the_specification(bool hasRow, bool hasConflict, IdentityLookupOutcome expected)
    {
        Assert.Equal(expected, PatientIdentityRules.DecideLookup(hasRow, hasConflict));
    }

    [Fact]
    public void Merge_into_itself_is_rejected()
    {
        var patientId = Guid.NewGuid();

        var problems = PatientIdentityRules.ValidateMerge(patientId, patientId);

        Assert.NotEmpty(problems);
        Assert.Contains(patientId.ToString(), problems[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Distinct_merge_targets_pass_pure_validation()
    {
        Assert.Empty(PatientIdentityRules.ValidateMerge(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void Merge_resolution_requires_a_known_incoming_patient_and_survivor()
    {
        var existing = Guid.NewGuid();
        var incoming = Guid.NewGuid();

        Assert.NotEmpty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.Merge, existing, null, existing));
        Assert.NotEmpty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.Merge, existing, incoming, null));
        Assert.NotEmpty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.Merge, existing, incoming, Guid.NewGuid()));
        Assert.Empty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.Merge, existing, incoming, existing));
        Assert.Empty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.Merge, existing, incoming, incoming));
    }

    [Fact]
    public void Keep_separate_resolution_must_not_select_a_foreign_survivor()
    {
        var existing = Guid.NewGuid();
        var incoming = Guid.NewGuid();

        Assert.Empty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.KeepSeparate, existing, incoming, null));
        Assert.NotEmpty(PatientIdentityRules.ValidateConflictResolution(IdentityConflictResolution.KeepSeparate, existing, incoming, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("1.2.840.10008.5.1.4.1.1.2", true)]
    [InlineData("1.2.3", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("1.2.03", false)]
    [InlineData("1.2.abc", false)]
    [InlineData("12", false)]
    [InlineData("1.2." , false)]
    public void Dicom_uid_plausibility_follows_the_specification(string? uid, bool expected)
    {
        Assert.Equal(expected, PatientIdentityRules.IsPlausibleDicomUid(uid));
    }

    [Fact]
    public void Empty_course_labels_are_rejected()
    {
        Assert.Equal("C1", PatientIdentityRules.NormalizeCourseLabel(" C1 "));
        Assert.Throws<ArgumentException>(() => PatientIdentityRules.NormalizeCourseLabel(" "));
    }
}
