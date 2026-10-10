using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// #126: from the backend's source to the generated schema, a property and an enum member have
/// the wire name System.Text.Json writes. <c>NamingTests</c> compares the algorithm with the real
/// policies; this checks that the schema is written with it.
/// </summary>
public sealed class WireNameTests
{
    private const string Source = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace MyApp;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        }

        public enum HostKind { IPAddress, HTTPProxy, Plain }

        public sealed record Host(string IPAddress, string URLs, string OrderId, HostKind Kind);

        [ApiController, Route("hosts")]
        public sealed class HostsController : ControllerBase
        {
            [HttpGet] public ActionResult<Host> Get() => default!;
        }
        """;

    [Fact]
    public void An_Acronym_At_The_Start_Of_A_Name_Is_Lowered_As_A_Whole()
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
        }).Model;
        var schema = TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .Single(f => f.RelativePath == "schema.ts").Contents;

        // Properties: camelCase is the framework default once AddControllers is there.
        Assert.Contains("ipAddress: string;", schema);
        Assert.Contains("urLs: string;", schema);
        Assert.Contains("orderId: string;", schema);
        Assert.DoesNotContain("iPAddress", schema);
        Assert.DoesNotContain("uRLs", schema);

        // Enum members: the converter's policy.
        Assert.Contains("\"ipAddress\"", schema);
        Assert.Contains("\"httpProxy\"", schema);
        Assert.Contains("\"plain\"", schema);
    }
}
