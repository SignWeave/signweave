using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #269, the premise of "closed": where the server writes the run-time type of a value whose
/// declared type is not sealed, so that a body of a declared form can carry members that type
/// does not have. Asked of a hosted backend: an instance of a derived class (with a member
/// <c>label</c> of its own) where the declared type is the base.
/// </summary>
public sealed class RuntimeTypePremiseTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class Crate { public int Count { get; set; } }
        public sealed class CratePlus : Crate { public string Label { get; set; } = "extra"; }
        public record Box(int Count);
        public sealed record BoxPlus(int Count, string Label) : Box(Count);
        public sealed record Holder(Crate Item);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);

            public static void Map(Microsoft.AspNetCore.Builder.WebApplication app)
            {
                Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, "/mw/generic",
                    (HttpContext context) => context.Response.WriteAsJsonAsync<Crate>(new CratePlus()));
                Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, "/mw/object",
                    (HttpContext context) => context.Response.WriteAsJsonAsync<object>(new CratePlus()));
            }
        }

        [ApiController, Route("rt")]
        public class RuntimeController : ControllerBase
        {
            [HttpGet("action-result")] public ActionResult<Crate> ActionResult() => new CratePlus();
            [HttpGet("ok-object")] public IActionResult OkObject() => Ok(new CratePlus());
            [HttpGet("typed")] public Ok<Crate> Typed() => TypedResults.Ok<Crate>(new CratePlus());
            [HttpGet("results")] public Results<Ok<Crate>, NotFound> InResults() => TypedResults.Ok<Crate>(new CratePlus());
            [HttpGet("plain")] public Crate Plain() => new CratePlus();
            [HttpGet("record")] public Ok<Box> Record() => TypedResults.Ok<Box>(new BoxPlus(1, "extra"));
            [HttpGet("member")] public Holder Member() => new Holder(new CratePlus());
            [HttpGet("list")] public List<Crate> List() => [new CratePlus()];
        }
        """;

    [Fact]
    public async Task Where_The_Server_Writes_The_Run_Time_Type()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var lines = new List<string>();
        foreach (var path in new[] { "rt/action-result", "rt/ok-object", "rt/typed", "rt/results", "rt/plain", "rt/record", "rt/member", "rt/list", "mw/generic", "mw/object" })
            lines.Add($"{path}: {await backend.Http.GetStringAsync("/" + path)}");

        Assert.Equal(
            [
                // A top-level body: the run-time type, also where the declared type is a record.
                """rt/action-result: {"label":"extra","count":0}""",
                """rt/ok-object: {"label":"extra","count":0}""",
                """rt/typed: {"label":"extra","count":0}""",
                """rt/results: {"label":"extra","count":0}""",
                """rt/plain: {"label":"extra","count":0}""",
                """rt/record: {"label":"extra","count":1}""",
                // A member and an element: the declared type.
                """rt/member: {"item":{"count":0}}""",
                """rt/list: [{"count":0}]""",
                // WriteAsJsonAsync<T>: T; with object, the run-time type.
                """mw/generic: {"count":0}""",
                """mw/object: {"label":"extra","count":0}""",
            ],
            lines);
    }
}
