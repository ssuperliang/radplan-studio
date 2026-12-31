using RadPlan.Persistence.Clinical;
using Xunit;

namespace RadPlan.Persistence.Tests;

/// <summary>
/// Specification-based unit tests for edit-lease rules (F2.1 T2.1.5): lazy expiry, TTL clamping
/// and the actionable diagnostics used by the API layer. No database required.
/// </summary>
public sealed class ClinicalEditLeaseRulesTests
{
    [Fact]
    public void Lease_expires_at_or_before_the_comparison_instant()
    {
        var now = DateTimeOffset.Parse("2026-12-31T12:00:00Z");

        Assert.True(ClinicalEditLeaseRules.IsExpired(now, now));
        Assert.True(ClinicalEditLeaseRules.IsExpired(now.AddSeconds(-1), now));
        Assert.False(ClinicalEditLeaseRules.IsExpired(now.AddTicks(1), now));
    }

    [Theory]
    [InlineData(0, 300, 300)]          // no request → configured default
    [InlineData(-5, 300, 300)]         // invalid request → configured default
    [InlineData(45, 300, 45)]          // explicit request inside bounds
    [InlineData(1, 300, 30)]           // below the floor → clamped
    [InlineData(7200, 300, 3600)]      // above the ceiling → clamped
    [InlineData(7200, 600, 3600)]      // above the ceiling with a different default
    public void Ttl_requests_are_clamped_into_the_configured_bounds(int requested, int configuredDefault, int expected)
    {
        Assert.Equal(expected, ClinicalEditLeaseRules.ResolveTtlSeconds(requested, configuredDefault));
    }

    [Fact]
    public void Held_by_other_diagnostic_is_actionable_and_names_holder_and_expiry()
    {
        var expires = DateTimeOffset.Parse("2026-12-31T12:05:00Z");
        var diagnostic = ClinicalEditLeaseRules.DescribeHeldByOther("issuer|editor-2", expires);

        Assert.Equal("clinical_edit_lease.held_by_other", diagnostic.Code);
        Assert.Contains("issuer|editor-2", diagnostic.Message);
        Assert.Contains("2026-12-31T12:05:00", diagnostic.Message);
    }

    [Fact]
    public void Expired_and_not_holder_diagnostics_are_actionable()
    {
        var leaseId = Guid.NewGuid();

        var expired = ClinicalEditLeaseRules.DescribeExpired(leaseId);
        Assert.Equal("clinical_edit_lease.expired", expired.Code);
        Assert.Contains(leaseId.ToString(), expired.Message);

        var notHolder = ClinicalEditLeaseRules.DescribeNotHolder(leaseId, "issuer|someone");
        Assert.Equal("clinical_edit_lease.not_holder", notHolder.Code);
        Assert.Contains("issuer|someone", notHolder.Message);
    }
}
