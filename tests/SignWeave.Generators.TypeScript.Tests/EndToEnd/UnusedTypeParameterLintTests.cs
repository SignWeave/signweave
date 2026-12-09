using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// #336: a generic type that does not use its type parameter keeps it as <c>_T</c> (#301), so that
/// <c>Page&lt;number&gt;</c> still compiles. typescript-eslint's <c>no-unused-vars</c> reports it; the
/// ESLint check allows it with <c>varsIgnorePattern: "^_"</c>, and this pins that the exception
/// hides nothing else.
/// </summary>
public sealed class UnusedTypeParameterLintTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;

        namespace Generic;

        public record Page<T>(int Total);

        [ApiController, Route("pages")]
        public class PagesController : ControllerBase
        {
            [HttpGet] public Page<string> Get() => new(0);
        }
        """;

    private static IReadOnlyList<(string RelativePath, string Contents)> Generate()
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(Source), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Generic",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test" })
            .Select(file => (file.RelativePath, file.Contents))
            .ToList();
    }

    [ESLintFact]
    public void The_Unused_Type_Parameter_Is_All_The_Unmodified_Preset_Reports_And_The_Exception_Allows_It()
    {
        var files = Generate();

        // The other finding is the entry point's two overloads (#360), a documented exception of its own.
        var findings = TypeScriptCheck.ESLintFindings(files);
        Assert.Equal(
            [("client.ts", "@typescript-eslint/unified-signatures"), ("schema.ts", "@typescript-eslint/no-unused-vars")],
            findings.Select(f => (f.File, f.Rule!)).Order());
        var finding = findings.Single(f => f.File == "schema.ts");
        var line = files.Single(file => file.RelativePath == "schema.ts").Contents.Split('\n')[finding.Line - 1];
        Assert.Equal("export interface Page<_T> {", line);

        TypeScriptCheck.AssertPassesESLint(files);
    }
}
