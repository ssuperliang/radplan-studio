using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace RadPlan.Security.Identity;

/// <summary>Accessor for the provisioned user account and token expiry of the current request.</summary>
public interface ICurrentUser
{
    UserAccount? Account { get; }

    DateTimeOffset? ExpiresAt { get; }
}

internal sealed class HttpContextCurrentUser : ICurrentUser
{
    internal const string AccountItemKey = "RadPlan.Security.UserAccount";

    private readonly IHttpContextAccessor _accessor;

    public HttpContextCurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    public UserAccount? Account =>
        _accessor.HttpContext?.Items.TryGetValue(AccountItemKey, out var value) == true
            ? value as UserAccount
            : null;

    public DateTimeOffset? ExpiresAt
    {
        get
        {
            var raw = _accessor.HttpContext?.User.FindFirst("exp")?.Value;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }

            return null;
        }
    }
}
