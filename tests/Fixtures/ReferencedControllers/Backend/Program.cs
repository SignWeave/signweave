using Microsoft.AspNetCore.Mvc;

namespace ReferencedControllers.Backend;

/// <summary>
/// The backend's entry point. A class of its own, not top-level statements, so that a test
/// project that hosts another backend as well has one <c>Program</c> only.
/// </summary>
public static class BackendProgram
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
        {
            // The default parts are the entry assembly and the referenced assemblies that reference
            // MVC; this one is taken out again, so its controller is not served.
            var hidden = parts.ApplicationParts.FirstOrDefault(p => p.Name == "ReferencedControllers.Hidden");
            if (hidden is not null)
                parts.ApplicationParts.Remove(hidden);
        });

        var app = builder.Build();
        app.MapControllers();
        app.Run();
    }
}

public sealed record Own(int Id);

[ApiController, Route("own")]
public sealed class OwnController : ControllerBase
{
    [HttpGet]
    public ActionResult<Own> Get() => new Own(1);
}
