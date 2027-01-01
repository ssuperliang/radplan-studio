using RadPlan.Contracts.Errors;
using Xunit;

namespace RadPlan.Contracts.Tests;

public sealed class ErrorCodeTests
{
    [Theory]
    [InlineData(400, RadPlanErrorCodes.ValidationFailed)]
    [InlineData(401, RadPlanErrorCodes.Unauthorized)]
    [InlineData(403, RadPlanErrorCodes.Forbidden)]
    [InlineData(404, RadPlanErrorCodes.NotFound)]
    [InlineData(405, RadPlanErrorCodes.MethodNotAllowed)]
    [InlineData(409, RadPlanErrorCodes.Conflict)]
    [InlineData(412, RadPlanErrorCodes.PreconditionFailed)]
    [InlineData(415, RadPlanErrorCodes.UnsupportedMediaType)]
    [InlineData(429, RadPlanErrorCodes.RateLimited)]
    [InlineData(500, RadPlanErrorCodes.InternalError)]
    [InlineData(503, RadPlanErrorCodes.ServiceUnavailable)]
    public void Maps_known_status_codes_to_stable_codes(int statusCode, string expected)
    {
        Assert.Equal(expected, RadPlanErrorCodes.ForStatusCode(statusCode));
    }

    [Fact]
    public void Falls_back_to_status_derived_code_for_unmapped_status()
    {
        Assert.Equal("http_418", RadPlanErrorCodes.ForStatusCode(418));
    }

    [Fact]
    public void All_codes_are_lower_snake_case()
    {
        var codes = typeof(RadPlanErrorCodes)
            .GetFields()
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(codes);
        // Codes may carry a dot namespace prefix (interop.operation_unsupported) — lowercase
        // snake_case segments only, no spaces, dashes or uppercase anywhere.
        Assert.All(codes, code => Assert.Matches("^[a-z][a-z0-9_]*([.][a-z0-9_]+)*$", code));
    }
}
