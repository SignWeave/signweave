using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #313: a controller or a hub whose client has the name of the entry point (<c>ShopController</c>
/// in a project <c>Shop</c>, a hub <c>ChatHub</c> in a project <c>ChatHub</c>). The entry point and its
/// wrapper get <c>Api</c> (ADR 0037), and the whole client type-checks. The backend is
/// <see cref="InlineBackends.RootNames"/>, the one the .NET client's test of the same name uses.
/// </summary>
public sealed class RootNameCollisionTests
{
    private static IReadOnlyList<SignWeave.Generators.TypeScript.EmittedFile> Generate(string project)
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.RootNames), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = project,
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(null),
        });
        return VueGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    /// <summary>
    /// A project <c>my-shop</c> with a <c>MyShopController</c>: the composable of the entry point
    /// is <c>useMyshopApiClient.ts</c>, so it is not <c>useMyShopClient.ts</c> on a file system
    /// that ignores case.
    /// </summary>
    [Theory]
    [InlineData("my-shop", "composables/useMyshopApiClient.ts")]
    [InlineData("Shop", "composables/useShopApiClient.ts")]
    [InlineData("Other", "composables/useOtherClient.ts")]
    public void No_Two_Files_Differ_In_Case_Only(string project, string entry)
    {
        var paths = Generate(project).Select(f => f.RelativePath).ToList();

        Assert.Contains(entry, paths);
        Assert.Equal(paths.Count, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [TypeScriptFact]
    public void Every_Project_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            new[] { "Shop", "Orders", "ChatHub", "my-shop" }.SelectMany(project => Generate(project).Select(f => (project + "/" + f.RelativePath, f.Contents))));
}
