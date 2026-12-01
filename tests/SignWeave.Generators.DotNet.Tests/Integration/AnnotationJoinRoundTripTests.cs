using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #273, ADR 0019 addendum: an annotation that says what the return type says already, as one
/// form on the wire, or what a declared <c>object</c> leaves open, gives the .NET client of the
/// annotated type declared alone; against a hosted backend.
/// </summary>
public sealed class AnnotationJoinRoundTripTests
{
    private const string Types = """
        public class Product { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }
        public class ProductDto { public int Id { get; set; } public string Name { get; set; } = ""; public decimal Price { get; set; } }
        public enum Color { Red, Green }
        public class Named { [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public Color C { get; set; } }
        public class Numbered { public Color C { get; set; } }
        """;

    private static readonly string Differing = Backend(
        ("Hue", "ActionResult<Named>", "Numbered", "new Named { C = Color.Green }"),
        ("Plain", "ActionResult<ProductDto>", "object", "new ProductDto { Id = 6, Name = \"f\" }"));

    [Fact]
    public async Task A_Member_Written_Otherwise_Makes_Two_Forms_And_An_Object_Annotation_Adds_None()
    {
        // The server writes the color of Named as a name: read as one form with Numbered, whose
        // color is a number, the client threw a JsonException.
        var client = InlineDotNetClient.Generate(Differing);
        await using var backend = await InlineBackend.HostAsync(Differing);

        Assert.EndsWith("Ok { Named = Named { C = Green }, Numbered =  }", await client.CallAsync(backend, "PClient", "HueAsync"));
        Assert.EndsWith("Ok { Value = ProductDto { Id = 6, Name = f, Price = 0 } }", await client.CallAsync(backend, "PClient", "PlainAsync"));
    }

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

    private static readonly string Joined = Backend(
        ("All", "ActionResult<IEnumerable<ProductDto>>", "List<ProductDto>", "new List<ProductDto> { new() { Id = 1, Name = \"a\" } }"),
        ("Raw", "ActionResult<Product>", "ProductDto", "Ok(new ProductDto { Id = 3, Name = \"c\" })"),
        ("Loose", "ActionResult<object>", "ProductDto", "new ProductDto { Id = 4, Name = \"d\" }"));

    private static readonly string Alone = Backend(
        ("All", "ActionResult<List<ProductDto>>", "List<ProductDto>", "new List<ProductDto> { new() { Id = 1, Name = \"a\" } }"),
        ("Raw", "ActionResult<ProductDto>", "ProductDto", "Ok(new ProductDto { Id = 3, Name = \"c\" })"),
        ("Loose", "ActionResult<ProductDto>", "ProductDto", "new ProductDto { Id = 4, Name = \"d\" }"));

    [Fact]
    public async Task The_Client_Is_The_One_Of_The_Annotated_Type_Declared_Alone_And_Reads_Each_Body()
    {
        var joined = InlineDotNetClient.Generate(Joined);
        var alone = InlineDotNetClient.Generate(Alone);

        Assert.Equal(alone.Files.Select(f => (f.RelativePath, f.Contents)), joined.Files.Select(f => (f.RelativePath, f.Contents)));
        Assert.DoesNotContain(joined.Diagnostics, d => d.Code == "SW2004");

        await using var backend = await InlineBackend.HostAsync(Joined);
        Assert.EndsWith("Ok { Value = System.Collections.Generic.List`1[Backend.Client.Contracts.ProductDto] }", await joined.CallAsync(backend, "PClient", "AllAsync"));
        Assert.EndsWith("Ok { Value = ProductDto { Id = 3, Name = c, Price = 0 } }", await joined.CallAsync(backend, "PClient", "RawAsync"));
        Assert.EndsWith("Ok { Value = ProductDto { Id = 4, Name = d, Price = 0 } }", await joined.CallAsync(backend, "PClient", "LooseAsync"));
    }
}
