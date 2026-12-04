using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #313 in the TypeScript family: a controller or a hub whose client has the name of the entry
/// point (<c>ShopController</c> in a project <c>Shop</c>, a hub <c>ChatHub</c> in a project
/// <c>ChatHub</c>). The entry point gets <c>Api</c> (ADR 0037), the clients keep their names, and
/// the whole client type-checks. The backend is <see cref="InlineBackends.RootNames"/>, the one
/// the .NET client's test of the same name generates from.
/// </summary>
public sealed class RootNameCollisionTests
{
    private static IReadOnlyList<EmittedFile> Generate(string project)
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.RootNames), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = project,
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        });
        return TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    [Theory]
    [InlineData("Shop", "createShopApiClient")]
    [InlineData("Orders", "createOrdersApiApiClient")] // OrdersController and OrdersApiController
    [InlineData("ChatHub", "createChatHubApiClient")]
    [InlineData("my-shop", "createMyshopApiClient")] // MyShopController: equal but for case
    [InlineData("Basket", "createBasketClient")]
    [InlineData("Other", "createOtherClient")]
    public void The_Entry_Point_Gets_Api_Where_A_Client_Has_Its_Name(string project, string factory)
    {
        var files = Generate(project);

        Assert.Contains($"export function {factory}(", files.Single(f => f.RelativePath == "client.ts").Contents, StringComparison.Ordinal);
        var rest = files.Single(f => f.RelativePath == "rest-client.ts").Contents;
        Assert.Contains("export function createShopClient(", rest, StringComparison.Ordinal);
        Assert.Contains("export function createOrdersApiClient(", rest, StringComparison.Ordinal);
        Assert.Contains("export function createMyShopClient(", rest, StringComparison.Ordinal);
        Assert.Contains("export function createChatHubClient(", rest, StringComparison.Ordinal);
        Assert.Contains("export function createChatHubClient(", files.Single(f => f.RelativePath == "hub-client.ts").Contents, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void Every_Project_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            new[] { "Shop", "Orders", "ChatHub", "my-shop" }.SelectMany(project => Generate(project).Select(f => (project + "/" + f.RelativePath, f.Contents))));
}
