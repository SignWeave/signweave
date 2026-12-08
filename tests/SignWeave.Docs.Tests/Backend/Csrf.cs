using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

// A rule against cross-site request forgery for the documentation's examples of a cookie session
// (#357): DocsExamplesTests hosts the Notebook backend once more behind it, with and without the
// hubs' paths. It is server code only and not embedded: no client is generated from it.
namespace Notebook;

public static class CsrfRule
{
    // docs:begin csrf-rule
    /// <summary>A writing request (POST, PUT, PATCH, DELETE) without the header is refused with 403.</summary>
    public static void UseCsrfHeaderRule(IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            var method = context.Request.Method;
            var reading = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
            if (!reading && context.Request.Headers["X-CSRF-Protection"] != "1")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
    // docs:end csrf-rule

    // docs:begin csrf-rule-without-hubs
    /// <summary>The rule for every path but the hubs': their negotiation is a POST of SignalR's own.</summary>
    public static void UseCsrfHeaderRuleWithoutHubs(IApplicationBuilder app)
        => app.UseWhen(context => !context.Request.Path.StartsWithSegments("/hubs"), UseCsrfHeaderRule);
    // docs:end csrf-rule-without-hubs
}
