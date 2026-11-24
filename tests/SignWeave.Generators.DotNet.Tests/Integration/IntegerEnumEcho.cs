using Microsoft.AspNetCore.Mvc;

namespace IntegerEnumEcho;

// A real controller for the tests of #163 on route constraints. The backend has no enum
// converter, so the enum is a number in JSON and a TypeScript client holds the number. Every
// route has a constraint that lets the member's number through, its name, or both. Each action
// answers the member routing and model binding gave it. The file is embedded as a resource as
// well, so the clients are generated from this very source.

public enum Colour
{
    Red,
    Green,
    Blue,
}

[ApiController]
[Route("colours")]
public sealed class ColoursController : ControllerBase
{
    /// <summary>No constraint: the name and the number both arrive.</summary>
    [HttpGet("plain/{colour}")]
    public ActionResult<string[]> Plain(Colour colour) => new[] { colour.ToString() };

    /// <summary>Only a number passes.</summary>
    [HttpGet("number/{colour:int}")]
    public ActionResult<string[]> Number(Colour colour) => new[] { colour.ToString() };

    /// <summary>Only letters pass.</summary>
    [HttpGet("alpha/{colour:alpha}")]
    public ActionResult<string[]> Alpha(Colour colour) => new[] { colour.ToString() };

    /// <summary>The numbers of this enum are too short.</summary>
    [HttpGet("long/{colour:minlength(2)}")]
    public ActionResult<string[]> Long(Colour colour) => new[] { colour.ToString() };

    /// <summary>The names of this enum are too long.</summary>
    [HttpGet("short/{colour:maxlength(1)}")]
    public ActionResult<string[]> Short(Colour colour) => new[] { colour.ToString() };

    /// <summary>A pattern only the names match.</summary>
    [HttpGet("caps/{colour:regex(^[[A-Z]])}")]
    public ActionResult<string[]> Caps(Colour colour) => new[] { colour.ToString() };

    /// <summary>A pattern only the numbers match.</summary>
    [HttpGet("digits/{colour:regex(^[[0-9]]+$)}")]
    public ActionResult<string[]> Digits(Colour colour) => new[] { colour.ToString() };
}
