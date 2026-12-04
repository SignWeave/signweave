using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #99: a single-response operation whose body is a value type used to emit
/// <c>DeserializeAsync&lt;int&gt;(…) ?? throw …</c>, which doesn't compile (CS0019).
/// </summary>
public sealed class ValueTypeResponseCompileTests
{
    [Fact]
    public void Single_Value_Type_Responses_Compile()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public enum Mood { Happy, Sad }

            [ApiController, Route("values")]
            public sealed class ValuesController : ControllerBase
            {
                [HttpGet("count")] public ActionResult<int> Count() => 1;
                [HttpGet("flag")] public Ok<bool> Flag() => default!;
                [HttpGet("id")] public Guid Id() => Guid.Empty;
                [HttpGet("mood")] public ActionResult<Mood> CurrentMood() => Mood.Happy;
                [HttpGet("name")] public ActionResult<string> Name() => "x";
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

        Assert.NotNull(assembly.GetType("MyApp.Client.Rest.ValuesClient", throwOnError: false));
    }
}
