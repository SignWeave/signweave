using Microsoft.AspNetCore.Mvc;

namespace ReferencedControllers.Hidden;

[ApiController, Route("hidden/items")]
public sealed class HiddenItemsController : ControllerBase
{
    [HttpGet]
    public ActionResult<int> Get() => 2;
}
