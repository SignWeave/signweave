using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace SampleBackend.Files;

/// <summary>
/// Demonstrates files in the generated clients (ADR 0026). Downloads: an MVC <c>FileResult</c> and a
/// <c>TypedResults.File</c> arm next to a JSON error arm, both named in Content-Disposition. Uploads:
/// a file with a form value, several files, and a form DTO; each answers with what it received.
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

    [HttpPost("uploads")]
    public async Task<ActionResult<UploadReceipt>> Upload(IFormFile file, [FromForm] string? title)
        => await ReceiptAsync(file, title, []);

    [HttpPost("uploads/batch")]
    public async Task<ActionResult<UploadReceipt[]>> UploadMany(IFormFileCollection files)
    {
        var receipts = new List<UploadReceipt>();
        foreach (var file in files)
            receipts.Add(await ReceiptAsync(file, null, []));
        return receipts.ToArray();
    }

    [HttpPost("documents")]
    public async Task<ActionResult<UploadReceipt>> UploadDocument([FromForm] DocumentForm document)
        => await ReceiptAsync(document.Attachment, document.Title, document.Tags);

    private static async Task<UploadReceipt> ReceiptAsync(IFormFile file, string? title, IReadOnlyList<string> tags)
    {
        using var reader = new StreamReader(file.OpenReadStream());
        return new UploadReceipt(file.FileName, file.ContentType, file.Length, await reader.ReadToEndAsync(), title, tags);
    }
}

/// <summary>A document upload: the form binds its members by name.</summary>
public sealed class DocumentForm
{
    public string Title { get; set; } = "";

    public required IFormFile Attachment { get; set; }

    public List<string> Tags { get; set; } = [];
}

/// <summary>What an upload received.</summary>
public sealed record UploadReceipt(string FileName, string? ContentType, long Length, string Text, string? Title, IReadOnlyList<string> Tags);
