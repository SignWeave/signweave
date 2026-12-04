using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #301: generic types that do not use their type parameter (<c>Marker&lt;T&gt;</c>), or use it
/// only in a map or in another generic type, type-check with <c>noUnusedParameters</c> and
/// <c>noUnusedLocals</c>, composables included. The backend is
/// <see cref="InlineBackends.GenericMembers"/>, the one the .NET and TypeScript tests use.
/// </summary>
public sealed class GenericMemberTypeCheckTests
{
    [TypeScriptFact]
    public void The_Client_Type_Checks()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.GenericMembers), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(null),
        });
        var files = VueGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });

        Assert.Contains("export interface Marker<_T> {", files.Single(f => f.RelativePath == "schema.ts").Contents, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)));
    }
}
