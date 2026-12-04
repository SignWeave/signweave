using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #311: members of a string enum whose names differ only in case get the same JSON name under
/// a naming policy that changes case (camelCase: <c>Mode</c>, <c>mode</c> and <c>MODE</c> are all
/// <c>mode</c>). JSON cannot tell them apart, which <c>SW4009</c> says. Without such a policy the
/// JSON names differ, and nothing is reported.
/// </summary>
public sealed class EnumJsonNameTests
{
    private static ExtractionResult Extract(string policy, string enumDeclaration = "public enum Cs { Mode = 0, mode = 1, MODE = 2, Other = 3 }")
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter({{policy}})));

            namespace Test
            {
                {{enumDeclaration}}

                [ApiController, Route("api/cs")]
                public class CsController : ControllerBase
                {
                    [HttpGet] public Cs Get([FromQuery] Cs v) => v;
                }
            }
            """);
        // The fixture builds a library, which has no entry point for the top-level statements.
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && d.Id != "CS8805"));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    [Fact]
    public void Members_With_One_Json_Name_Are_Reported()
    {
        var result = Extract("JsonNamingPolicy.CamelCase");

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW4009");
        Assert.Equal("Test.Cs", warning.Subject);
        Assert.Equal(
            "'Mode', 'mode' and 'MODE' have the same JSON name 'mode'. In JSON neither the server nor a client can tell them apart: "
            + "each reads 'mode' as one member. In a path, a query, a header and a form the typescript, vue and react clients send "
            + "the number of 'Mode' for 'mode'; the dotnet client sends the number of the member it holds.",
            warning.Message);
        Assert.True(result.Model.Types.OfType<EnumType>().Single().HasNamesDifferingOnlyInCase());
    }

    [Fact]
    public void Members_With_Their_Own_Json_Names_Are_Not_Reported()
    {
        var result = Extract("");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4009");
    }

    [Fact]
    public void Members_Given_One_Json_Name_Are_Reported_With_The_Name_The_Clients_Send()
    {
        var result = Extract("", """public enum Cs { [JsonStringEnumMemberName("x")] Fast, [JsonStringEnumMemberName("x")] Quick }""");

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW4009");
        Assert.EndsWith(
            "the typescript, vue and react clients send the name 'Fast' for 'x'; the dotnet client sends the name of the member it holds.",
            warning.Message);
    }
}
