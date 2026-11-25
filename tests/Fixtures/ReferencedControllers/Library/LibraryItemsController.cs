using Microsoft.AspNetCore.Mvc;

namespace ReferencedControllers.Library;

/// <summary>An item the library's controller answers with.</summary>
public sealed record LibraryItem(int Id, string Name);

[ApiController, Route("library/items")]
public sealed class LibraryItemsController : ControllerBase
{
    [HttpGet]
    public ActionResult<LibraryItem> Get() => new LibraryItem(1, "from the library");
}
