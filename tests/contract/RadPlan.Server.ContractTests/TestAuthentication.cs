using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace RadPlan.Server.ContractTests;

/// <summary>
/// Test-only host factory using the non-production Development signing-key authentication mode
/// (startup validation rejects this mode in Production). Tokens are signed with a fixed test key.
/// </summary>
internal static class TestAuthentication
{
    public const string SigningKey = "radplan-test-signing-key-0123456789abcdef";
    public const string Issuer = "https://radplan.test/dev";
    public const string Audience = "radplan-api";

    public static WebApplicationFactory<Program> CreateFactory(
        string? connectionString = null,
        string? artifactsRoot = null,
        IReadOnlyDictionary<string, string?>? extraConfiguration = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Authentication:Mode"] = "Development",
                    ["Authentication:SigningKey"] = SigningKey,
                    ["Authentication:DevelopmentIssuer"] = Issuer,
                    ["Authentication:Audience"] = Audience,
                    ["Authentication:RoleClaimType"] = "role",
                };
                if (connectionString is not null)
                {
                    values["Persistence:ConnectionString"] = connectionString;
                }

                if (artifactsRoot is not null)
                {
                    values["Artifacts:Backend"] = "FileSystem";
                    values["Artifacts:RootDirectory"] = artifactsRoot;
                }

                if (extraConfiguration is not null)
                {
                    foreach (var pair in extraConfiguration)
                    {
                        values[pair.Key] = pair.Value;
                    }
                }

                configuration.AddInMemoryCollection(values);
            });
        });
    }

    public static string CreateToken(
        string subject = "user-1",
        string name = "Test User",
        IEnumerable<string>? roles = null,
        DateTimeOffset? expires = null,
        DateTimeOffset? notBefore = null,
        string? issuer = null,
        string? audience = null,
        string? key = null)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject),
            new("name", name),
        };
        if (roles is not null)
        {
            claims.AddRange(roles.Select(role => new Claim("role", role)));
        }

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key ?? SigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: issuer ?? Issuer,
            audience: audience ?? Audience,
            claims: claims,
            notBefore: (notBefore ?? now.AddMinutes(-1)).UtcDateTime,
            expires: (expires ?? now.AddMinutes(10)).UtcDateTime,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
