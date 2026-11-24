using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// A <c>[JsonPropertyName]</c> override on the server (<see cref="FieldShape.WireName"/>) must
/// survive into the generated .NET contract: the client's naming policy may not rename it.
/// </summary>
public sealed class WireNameRoundTripTests
{
    private static Model BuildModel() => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types =
        [
            new RecordType
            {
                Id = new TypeId("Test.WireDto"),
                Name = "WireDto",
                Filter = FilterMetadata.Empty,
                SourceKind = RecordSourceKind.Record,
                Fields =
                [
                    new FieldShape { Name = "UserId", WireName = "user_id", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty },
                    new FieldShape { Name = "DisplayName", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty },
                ],
            },
        ],
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    public static TheoryData<string, string> Policies => new()
    {
        { "camelCase", "displayName" },
        { "snake_case", "display_name" },
        { "asWritten", "DisplayName" },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public void Renamed_Member_Round_Trips_Under_Every_Naming_Policy(string policy, string displayNameKey)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = policy switch
            {
                "camelCase" => JsonNamingPolicy.CamelCase,
                "snake_case" => JsonNamingPolicy.SnakeCaseLower,
                _ => null,
            },
        };
        var contracts = ContractsEmitter.Emit(BuildModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        var dtoType = GeneratedCodeCompiler.Compile([contracts]).GetType("Test.Generated.Contracts.WireDto", throwOnError: true)!;

        var dto = JsonSerializer.Deserialize($$"""{"user_id":7,"{{displayNameKey}}":"a"}""", dtoType, options)!;
        var json = JsonSerializer.Serialize(dto, dtoType, options);

        Assert.Equal(7, dtoType.GetProperty("UserId")!.GetValue(dto));
        Assert.Equal("a", dtoType.GetProperty("DisplayName")!.GetValue(dto));
        Assert.Contains("\"user_id\":7", json);
    }

    /// <summary>
    /// #210: a wire name that is no identifier, and a discriminator that needs escaping, reach
    /// the generated record as the exact text, under a kebab-case policy as well.
    /// </summary>
    [Fact]
    public void A_Wire_Name_That_Is_No_Identifier_Is_Carried_Exactly()
    {
        var compilation = SourceCompilation.Build("""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp;

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower);
            }

            public sealed record Item(
                [property: JsonPropertyName("x-id")] string Id,
                [property: JsonPropertyName("1st")] int First,
                [property: JsonPropertyName("say \"hi\"")] string? Quoted,
                string PlainName);

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "@kind \"k\"")]
            [JsonDerivedType(typeof(Circle), "round \"one\"")]
            public abstract record Figure(string Label);
            public sealed record Circle(string Label, double Radius) : Figure(Label);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpPost] public ActionResult<Item> Create(Item item) => default!;
                [HttpPost("figure")] public ActionResult<Figure> Draw(Figure figure) => default!;
            }
            """);
        var model = SignWeave.Roslyn.Extraction.SymbolExtractor.ExtractFromCompilation(compilation, new SignWeave.Roslyn.Extraction.ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        }).Model;
        var contracts = ContractsEmitter.Emit(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        var assembly = GeneratedCodeCompiler.Compile([contracts]);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

        var itemType = assembly.GetType("Test.Generated.Contracts.Item", throwOnError: true)!;
        const string ItemJson = """{"x-id":"a","1st":1,"say \u0022hi\u0022":"q","plain-name":"p"}""";
        var item = JsonSerializer.Deserialize(ItemJson, itemType, options)!;
        Assert.Equal("a", itemType.GetProperty("Id")!.GetValue(item));
        Assert.Equal(1, itemType.GetProperty("First")!.GetValue(item));
        Assert.Equal("q", itemType.GetProperty("Quoted")!.GetValue(item));
        Assert.Equal("p", itemType.GetProperty("PlainName")!.GetValue(item));
        Assert.Equal(ItemJson, JsonSerializer.Serialize(item, itemType, options));

        var figureType = assembly.GetType("Test.Generated.Contracts.Figure", throwOnError: true)!;
        const string FigureJson = """{"@kind \u0022k\u0022":"round \u0022one\u0022","radius":2,"label":"l"}""";
        var figure = JsonSerializer.Deserialize(FigureJson, figureType, options)!;
        Assert.Equal("Circle", figure.GetType().Name);
        Assert.Equal(FigureJson, JsonSerializer.Serialize(figure, figureType, options));
    }

    /// <summary>
    /// #164: the client's serializer options get the policy the backend has, also
    /// <c>KebabCaseUpper</c>, and none where the backend sets <c>null</c>.
    /// </summary>
    [Theory]
    [InlineData("JsonNamingPolicy.KebabCaseUpper", "PropertyNamingPolicy = global::System.Text.Json.JsonNamingPolicy.KebabCaseUpper,", "JsonStringEnumConverter(global::System.Text.Json.JsonNamingPolicy.KebabCaseUpper)")]
    [InlineData("null", null, "JsonStringEnumConverter(null)")]
    public void The_Clients_Options_Have_The_Backends_Policy(string policy, string? property, string converter)
    {
        var compilation = SourceCompilation.Build($$"""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp;

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o =>
                    {
                        o.JsonSerializerOptions.PropertyNamingPolicy = {{policy}};
                        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter({{policy}}));
                    });
            }

            public enum Kind { NextDay }
            public sealed record Item(string OrderId, Kind Kind);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpPost] public ActionResult<Item> Create(Item item) => default!;
            }
            """);
        var extraction = SignWeave.Roslyn.Extraction.SymbolExtractor.ExtractFromCompilation(compilation, new SignWeave.Roslyn.Extraction.ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });

        Assert.Empty(extraction.Diagnostics);
        foreach (var file in files.Where(f => f.RelativePath is "Rest/RestClients.cs" || f.RelativePath.EndsWith("Client.cs", StringComparison.Ordinal) && f.Contents.Contains("JsonSerializerOptions", StringComparison.Ordinal)))
        {
            if (property is null)
                Assert.DoesNotContain("PropertyNamingPolicy = global::", file.Contents);
            else
                Assert.Contains(property, file.Contents);
            Assert.Contains(converter, file.Contents);
        }
    }
}
