using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

// A second backend for the documentation's examples: one that declares an error body for the
// whole API (a global arm, ADR 0032). Compiled into the tests and embedded, like Notebook.cs.
namespace Reporting;

// docs:begin global-arm
public sealed record ErrorInfo(string Code, string Message);

public static class Startup
{
    public static IMvcBuilder AddBackend(IServiceCollection services)
        => services.AddControllers(options =>
        {
            // Every operation can answer 500 with an ErrorInfo: the middleware below writes it.
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(500));
        });

    public static void UseErrors(WebApplication app)
        => app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (InvalidOperationException e)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsJsonAsync(new ErrorInfo("failed", e.Message));
            }
        });
}
// docs:end global-arm

public sealed record Report(int Id, string Title);

// docs:begin reports-controller
[ApiController, Route("reports")]
public sealed class ReportsController : ControllerBase
{
    [HttpGet("{id:int}")]
    public ActionResult<Report> Get(int id)
        => id == 13 ? throw new InvalidOperationException("Report 13 cannot be built.") : new Report(id, $"Report {id}");
}
// docs:end reports-controller
