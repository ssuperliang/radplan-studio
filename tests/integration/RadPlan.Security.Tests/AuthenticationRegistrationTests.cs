using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using RadPlan.Security.Authentication;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class AuthenticationRegistrationTests
{
    [Fact]
    public void Development_mode_configures_symmetric_key_validation_and_events()
    {
        var options = ResolveOptions(new Dictionary<string, string?>
        {
            ["Authentication:Mode"] = "Development",
            ["Authentication:SigningKey"] = "0123456789012345678901234567890123456789",
            ["Authentication:DevelopmentIssuer"] = "https://radplan.test/dev",
            ["Authentication:Audience"] = "radplan-api",
            ["Authentication:ClockSkewSeconds"] = "15",
        }, Environments.Development);

        Assert.False(options.MapInboundClaims);
        Assert.False(options.IncludeErrorDetails);
        Assert.Null(options.Authority);
        Assert.NotNull(options.Events);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateLifetime);
        Assert.True(options.TokenValidationParameters.RequireExpirationTime);
        Assert.True(options.TokenValidationParameters.RequireSignedTokens);
        Assert.Equal("https://radplan.test/dev", options.TokenValidationParameters.ValidIssuer);
        Assert.Equal("radplan-api", options.TokenValidationParameters.ValidAudience);
        Assert.Equal("role", options.TokenValidationParameters.RoleClaimType);
        Assert.Equal(TimeSpan.FromSeconds(15), options.TokenValidationParameters.ClockSkew);
        Assert.Equal([SecurityAlgorithms.HmacSha256], options.TokenValidationParameters.ValidAlgorithms);
        Assert.IsType<SymmetricSecurityKey>(options.TokenValidationParameters.IssuerSigningKey);
    }

    [Fact]
    public void Oidc_mode_configures_https_authority_discovery_without_symmetric_key()
    {
        var options = ResolveOptions(new Dictionary<string, string?>
        {
            ["Authentication:Mode"] = "Oidc",
            ["Authentication:Authority"] = "https://identity.example.com/realms/radplan",
            ["Authentication:Audience"] = "radplan-api",
        }, Environments.Production);

        Assert.False(options.MapInboundClaims);
        Assert.Equal("https://identity.example.com/realms/radplan", options.Authority);
        Assert.True(options.RequireHttpsMetadata);
        Assert.NotNull(options.Events);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
        Assert.Equal("radplan-api", options.TokenValidationParameters.ValidAudience);
        Assert.Null(options.TokenValidationParameters.IssuerSigningKey);
        Assert.Null(options.TokenValidationParameters.ValidAlgorithms);
    }

    private static JwtBearerOptions ResolveOptions(Dictionary<string, string?> values, string environmentName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        var environment = new HostingEnvironment
        {
            EnvironmentName = environmentName,
            ApplicationName = "RadPlan.Security.Tests",
        };
        services.AddRadPlanSecurity(configuration, environment);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
    }
}
