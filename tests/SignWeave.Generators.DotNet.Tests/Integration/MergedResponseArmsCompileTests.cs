using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// ADR 0017: merged response arms — optional bodies (reference and value types), several bodies
/// for one status, and a single optional-body response — must produce a client that compiles.
/// </summary>
public sealed class MergedResponseArmsCompileTests
{
    [Fact]
    public void Generated_Rest_Client_With_Merged_Arms_Compiles()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record A(int X);
            public sealed record B(string Y);

            [ApiController, Route("merged")]
            public sealed class MergedController : ControllerBase
            {
                [HttpGet("union")] public Results<Ok<A>, Ok<B>, NotFound, NotFound<ProblemDetails>> Union() => default!;
                [HttpGet("value")] public Results<Ok<int>, Ok, Conflict> OptionalValue() => default!;
                [HttpGet("single")] public Results<Ok<A>, Ok> SingleOptional() => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
        }).Model;

        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "MyApp.Client",
            EmitBanner = false,
        });

        var assembly = GeneratedCodeCompiler.Compile(
            files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs"));

        Assert.NotNull(assembly.GetType("MyApp.Client.Rest.MergedUnionResult", throwOnError: false));
    }
}
