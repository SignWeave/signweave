using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace SampleBackend.Items;

[ApiController]
[Route("items")]
public sealed class ItemsController : ControllerBase
{
    [HttpGet("{id:guid}")]
    public Results<Ok<ItemDto>, NotFound<ProblemDetails>, BadRequest<string>> Get(Guid id)
    {
        // Demonstration only — always returns Ok for the wire-gate test.
        return TypedResults.Ok(new ItemDto(id, "Demo", ItemCategory.Electronics));
    }

    /// <summary>
    /// Demonstrates the ProblemDetails error bodies (RFC 9457) in the generated clients: a
    /// validation failure (400, HttpValidationProblemDetails) and a conflict (409, ProblemDetails).
    /// </summary>
    [HttpPost]
    public Results<Created<ItemDto>, ValidationProblem, Conflict<ProblemDetails>> Create([FromBody] ItemDto item)
    {
        if (string.IsNullOrWhiteSpace(item.Name))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(ItemDto.Name)] = ["Name is required."],
            });
        }

        return TypedResults.Created($"/items/{item.Id}", item);
    }
}
