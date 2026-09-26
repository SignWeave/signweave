using System.Collections;
using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #43 / ADR 0016: the generated ProblemDetails family reads real RFC 9457 bodies — fixed
/// lowercase names under any naming policy, top-level extension members, validation errors.
/// Extracts an inline backend, generates the .NET client and compiles it in-process.
/// </summary>
public sealed class ProblemDetailsRoundTripTests
{
    private static System.Reflection.Assembly GenerateAndCompile(NamingConvention policy)
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")] public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Get(int id) => default!;
                [HttpPost] public Results<Created<ItemDto>, ValidationProblem> Create(ItemDto dto) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        }).Model;
        var json = new JsonContext { PropertyNaming = policy, DefaultEnumNaming = policy };
        model = model with { Serialization = new SerializationContext { Rest = json, SignalR = json } };

        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath == "Contracts.cs"));
    }

    [Theory]
    [InlineData(NamingConvention.CamelCase)]
    [InlineData(NamingConvention.AsWritten)]
    public void ProblemDetails_Binds_Standard_And_Extension_Members(NamingConvention policy)
    {
        var type = GenerateAndCompile(policy).GetType("MyApp.Client.Contracts.ProblemDetails", throwOnError: true)!;
        var options = new JsonSerializerOptions { PropertyNamingPolicy = policy == NamingConvention.CamelCase ? JsonNamingPolicy.CamelCase : null };

        var problem = JsonSerializer.Deserialize(
            """{"type":"about:blank","title":"Not Found","status":404,"traceId":"00-abc","code":"ITEM_GONE"}""", type, options)!;

        Assert.Equal("Not Found", type.GetProperty("Title")!.GetValue(problem));
        Assert.Equal(404, type.GetProperty("Status")!.GetValue(problem));
        var extensions = (IDictionary)type.GetProperty("Extensions")!.GetValue(problem)!;
        Assert.Equal("00-abc", ((JsonElement)extensions["traceId"]!).GetString());
        Assert.Equal("ITEM_GONE", ((JsonElement)extensions["code"]!).GetString());
    }

    [Fact]
    public void HttpValidationProblemDetails_Binds_Errors_And_Inherited_Members()
    {
        var assembly = GenerateAndCompile(NamingConvention.CamelCase);
        var type = assembly.GetType("MyApp.Client.Contracts.HttpValidationProblemDetails", throwOnError: true)!;

        var problem = JsonSerializer.Deserialize(
            """{"title":"One or more validation errors occurred.","status":400,"errors":{"Name":["Required"]},"traceId":"t"}""",
            type, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;

        Assert.Equal(400, type.GetProperty("Status")!.GetValue(problem));
        var errors = (IDictionary<string, string[]>)type.GetProperty("Errors")!.GetValue(problem)!;
        Assert.Equal(["Required"], errors["Name"]);
        Assert.True(type.IsAssignableTo(assembly.GetType("MyApp.Client.Contracts.ProblemDetails", throwOnError: true)));
        Assert.NotNull(type.GetProperty("Extensions")!.GetValue(problem));
    }
}
