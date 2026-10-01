using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace SampleBackend.Files;

/// <summary>
/// Demonstrates file downloads in the generated clients (ADR 0026): an MVC <c>FileResult</c> and a
/// <c>TypedResults.File</c> arm next to a JSON error arm. Both name the file in Content-Disposition.
/// </summary>
[ApiController]
[Route("files")]
public sealed class FilesController : ControllerBase
{
    // A 1×1 transparent PNG.
    private static readonly byte[] Logo = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    [HttpGet("report")]
    [Produces("text/csv")]
    public FileContentResult Report()
        => File(Encoding.UTF8.GetBytes("id,name\n1,Demo\n"), "text/csv", "report.csv");

    [HttpGet("images/{name}")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "image/png")]
    public Results<FileContentHttpResult, NotFound<ProblemDetails>> Image(string name)
        => name == "logo"
            ? TypedResults.File(Logo, "image/png", "logo.png")
            : TypedResults.NotFound(new ProblemDetails { Title = "No such image", Status = StatusCodes.Status404NotFound });
}
