using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace RadPlan.Security.Http;

/// <summary>
/// Cache policy for API responses. API payloads can contain patient information and are never
/// stored by browsers, proxies or intermediate caches; <c>X-Content-Type-Options: nosniff</c>
/// prevents content-type guessing on downloaded artifacts.
/// </summary>
public static class NoStoreCachePolicyExtensions
{
    public const string NoStoreHeader = "no-store";

    public static IApplicationBuilder UseNoStoreApiCachePolicy(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.Headers.CacheControl = NoStoreHeader;
                context.Response.Headers.Pragma = "no-cache";
                context.Response.Headers.XContentTypeOptions = "nosniff";
            }

            await next(context);
        });
    }
}
