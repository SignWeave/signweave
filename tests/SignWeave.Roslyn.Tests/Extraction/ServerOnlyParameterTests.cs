using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #132 §2, ADR 0026: only an explicit list of parameters is server-only. Any other framework type
/// is an ordinary parameter instead of silently vanishing.
/// </summary>
public sealed class ServerOnlyParameterTests
{
    private static ExtractionResult Extract(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Security.Claims;
            using System.Threading;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            namespace Test;
            public interface IClock { }
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    [Fact]
    public void Server_Only_Parameters_Are_Stripped()
    {
        var operation = Extract("""
            [HttpGet("{id}")]
            public int Get(int id, CancellationToken ct, HttpContext context, HttpRequest request, HttpResponse response,
                ClaimsPrincipal user, [FromServices] IClock clock, [FromKeyedServices("utc")] IClock keyed) => 1;
            """).Model.Rest.Single().Operations.Single();

        Assert.Equal(["id"], operation.Parameters.Select(p => p.Name));
    }

    [Fact]
    public void Other_Framework_Types_Are_Ordinary_Parameters()
    {
        var result = Extract("""[HttpGet] public int Get([FromQuery] PathString path) => 1;""");

        Assert.Equal(["path"], result.Model.Rest.Single().Operations.Single().Parameters.Select(p => p.Name));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW4002");
    }
}
