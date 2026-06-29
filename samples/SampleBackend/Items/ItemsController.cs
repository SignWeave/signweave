using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace SampleBackend.Items;

[ApiController]
[Route("items")]
public sealed class ItemsController : ControllerBase
{
    [HttpGet("{id:guid}")]
    public Results<Ok<ItemDto>, NotFound, BadRequest<string>> Get(Guid id)
    {
        // Demonstration only — always returns Ok for the wire-gate test.
        return TypedResults.Ok(new ItemDto(id, "Demo", ItemCategory.Electronics));
    }
}
