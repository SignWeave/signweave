using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #273, ADR 0019 addendum: an annotation that says what the return type says already, as one
/// form on the wire (a collection of another shape, a structurally identical type), or that says
/// what a declared <c>object</c> leaves open, gives the client it gave before annotations joined
/// the declared arm: the same as the annotated type declared alone. Against a hosted backend.
/// </summary>
public sealed class AnnotationJoinRoundTripTests
{
    private const string Types = """
        public class Product { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }
        public class ProductDto { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }
        public class Wider { public int Id { get; set; } public string Name { get; set; } = ""; public string Extra { get; set; } = ""; }
        public enum Color { Red, Green }
        public class Named { [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public Color C { get; set; } }
        public class Numbered { public Color C { get; set; } }
        """;

    /// <summary>A backend whose actions declare their return types with the annotations of their status 200.</summary>
    private static string Backend(params (string Name, string ReturnType, string Annotated, string Value)[] actions) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        {{Types}}

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/p")]
        public class PController : ControllerBase
        {
        {{string.Join("\n", actions.Select(a => $"    [HttpGet(\"{a.Name.ToLowerInvariant()}\"), ProducesResponseType(typeof({a.Annotated}), 200), ProducesResponseType(404)] public {a.ReturnType} {a.Name}() => {a.Value};"))}}
        }
        """;

    private static readonly (string Name, string ReturnType, string Annotated, string Value)[] Joined =
    [
        ("All", "ActionResult<IEnumerable<ProductDto>>", "List<ProductDto>", "new List<ProductDto> { new() { Id = 1, Name = \"a\" } }"),
        ("Top", "ActionResult<List<ProductDto>>", "ProductDto[]", "new List<ProductDto> { new() { Id = 2, Name = \"b\" } }"),
        ("Raw", "ActionResult<Product>", "ProductDto", "Ok(new ProductDto { Id = 3, Name = \"c\" })"),
        ("Loose", "ActionResult<object>", "ProductDto", "new ProductDto { Id = 4, Name = \"d\" }"),
    ];

    private static readonly (string Name, string ReturnType, string Annotated, string Value)[] Alone =
    [
        ("All", "ActionResult<List<ProductDto>>", "List<ProductDto>", "new List<ProductDto> { new() { Id = 1, Name = \"a\" } }"),
        ("Top", "ActionResult<ProductDto[]>", "ProductDto[]", "new[] { new ProductDto { Id = 2, Name = \"b\" } }"),
        ("Raw", "ActionResult<ProductDto>", "ProductDto", "Ok(new ProductDto { Id = 3, Name = \"c\" })"),
        ("Loose", "ActionResult<ProductDto>", "ProductDto", "new ProductDto { Id = 4, Name = \"d\" }"),
    ];

    [Fact]
    public void The_Client_Is_The_One_Of_The_Annotated_Type_Declared_Alone()
    {
        var joined = RecordedRequests.Generate(InlineBackend.Compile(Backend(Joined)));
        var alone = RecordedRequests.Generate(InlineBackend.Compile(Backend(Alone)));

        Assert.Equal(alone.Select(f => (f.RelativePath, f.Contents)), joined.Select(f => (f.RelativePath, f.Contents)));
        Assert.DoesNotContain("interface Product ", joined.Single(f => f.RelativePath == "schema.ts").Contents, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_Types_That_Differ_On_The_Wire_Are_Two_Forms_Told_Apart()
    {
        var restClient = RecordedRequests.Generate(InlineBackend.Compile(Backend(("Wide", "ActionResult<ProductDto>", "Wider", "Ok(new Wider { Id = 5, Name = \"e\", Extra = \"x\" })"))))
            .Single(f => f.RelativePath == "rest-client.ts").Contents;

        // Wider has Extra, which ProductDto does not have; ProductDto has Price.
        Assert.Contains("""{ status: 200; kind: "ProductDto"; body: ProductDto; unexpected?: false } | { status: 200; kind: "Wider"; body: Wider; unexpected?: false }""", restClient, StringComparison.Ordinal);
    }


    private static string DifferingBackend() => Backend(
        // The server writes the color as a name for Named and as a number for Numbered.
        ("Hue", "ActionResult<Named>", "Numbered", "new Named { C = Color.Green }"),
        // An annotation of object says nothing: the declared type is the body.
        ("Plain", "ActionResult<ProductDto>", "object", "new ProductDto { Id = 6, Name = \"f\" }"));

    private const string DifferingScript = """
        import { createPClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const p = createPClient(adapter);
            console.log("RESULT " + JSON.stringify(await p.hue()));
            console.log("RESULT " + JSON.stringify(await p.plain()));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Member_Written_Otherwise_Makes_Two_Forms_And_An_Object_Annotation_Adds_None()
    {
        var source = DifferingBackend();
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));
        await using var backend = await InlineBackend.HostAsync(source);

        var results = await ReplayedResponses.RoundTripAsync(files, DifferingScript, backend.Http);

        var restClient = files.Single(f => f.RelativePath == "rest-client.ts").Contents;
        Assert.Contains("plain(options?: RequestOptions): Promise<{ status: 200; body: ProductDto; unexpected?: false }", restClient, StringComparison.Ordinal);
        Assert.Equal(
            [
                """{"status":200,"kind":"Named","body":{"c":"Green"}}""",
                """{"status":200,"body":{"id":6,"name":"f","price":0}}""",
            ],
            results.Select(r => r.GetRawText()));
    }

    private const string Script = """
        import { createPClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const p = createPClient(adapter);
            console.log("RESULT " + JSON.stringify(await p.all()));
            console.log("RESULT " + JSON.stringify(await p.top()));
            console.log("RESULT " + JSON.stringify(await p.raw()));
            console.log("RESULT " + JSON.stringify(await p.loose()));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Body_Arrives_As_The_Annotated_Type()
    {
        var source = Backend(Joined);
        await using var backend = await InlineBackend.HostAsync(source);

        var results = await ReplayedResponses.RoundTripAsync(RecordedRequests.Generate(InlineBackend.Compile(source)), Script, backend.Http);

        Assert.Equal(
            [
                """{"status":200,"body":[{"id":1,"name":"a","price":0}]}""",
                """{"status":200,"body":[{"id":2,"name":"b","price":0}]}""",
                """{"status":200,"body":{"id":3,"name":"c","price":0}}""",
                """{"status":200,"body":{"id":4,"name":"d","price":0}}""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
