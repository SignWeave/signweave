using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #266: every request of a generated REST method says which operation it belongs to, by the
/// names the client has (<c>rest.&lt;controller&gt;</c>, the method), and whether the operation is
/// anonymous. The value is a frozen constant per operation, not an object made per call, so an
/// adapter cannot change it for later requests.
/// </summary>
public sealed class OperationContextEmitterTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            namespace MyApp;

            public sealed record Credentials(string User, string Password);
            public sealed record Session(string Token);
            // Named like the runtime's own type and like the global the constants call: neither may break the client.
            public sealed record HttpOperation(string Name);
            public sealed record Object(int Id);

            [ApiController, Route("session")]
            public sealed class SessionController : ControllerBase
            {
                [HttpPost] public Results<Ok<Session>, UnauthorizedHttpResult> Open(Credentials credentials) => default!;
                [HttpDelete, Authorize] public NoContent Close() => default!;
            }

            [ApiController, Route("order-lines"), Authorize(Roles = "staff")]
            public sealed class OrderLinesController : ControllerBase
            {
                [HttpGet] public ActionResult<string[]> GetAll() => default!;
                [HttpGet("count"), AllowAnonymous, ClientRename("countThem")] public ActionResult<int> Count() => default!;
                [HttpPost("named"), AllowAnonymous] public ActionResult<HttpOperation> Named(Object value) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Entry => Files.Value.First(f => f.RelativePath == "client.ts").Contents;

    [Fact]
    public void Each_Operation_Has_A_Constant_With_The_Names_Of_The_Client_And_Whether_It_Is_Anonymous()
    {
        Assert.Contains("const operation$session$open = Object.freeze({ controller: \"session\", action: \"open\", anonymous: true });\n", Client, StringComparison.Ordinal);
        Assert.Contains("const operation$session$close = Object.freeze({ controller: \"session\", action: \"close\", anonymous: false });\n", Client, StringComparison.Ordinal);
        Assert.Contains("const operation$orderLines$getAll = Object.freeze({ controller: \"orderLines\", action: \"getAll\", anonymous: false });\n", Client, StringComparison.Ordinal);
        Assert.Contains("const operation$orderLines$countThem = Object.freeze({ controller: \"orderLines\", action: \"countThem\", anonymous: true });\n", Client, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Names_Are_Those_Of_The_Entry_Point_And_The_Methods()
    {
        Assert.Contains("readonly session: restClients.SessionClientWithUrls;", Entry, StringComparison.Ordinal);
        Assert.Contains("readonly orderLines: restClients.OrderLinesClientWithUrls;", Entry, StringComparison.Ordinal);
        Assert.Contains("    countThem(options?: RequestOptions): Promise<", Client, StringComparison.Ordinal);
        Assert.Contains("    getAll(options?: RequestOptions): Promise<", Client, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_Request_Passes_Its_Operation()
    {
        Assert.Contains("const response = await adapter.request({\n                operation: operation$session$open,\n                method: \"POST\",", Client, StringComparison.Ordinal);
        Assert.Contains("operation: operation$orderLines$countThem,\n                method: \"GET\",", Client, StringComparison.Ordinal);
        Assert.Equal(5, Client.Split("                operation: operation$").Length - 1);
    }

    [Fact]
    public void A_Schema_Type_Named_Like_The_Global_Object_Is_Imported_Under_An_Alias()
        => Assert.Contains("Object as $Object", Client, StringComparison.Ordinal);

    [TypeScriptFact]
    public void The_Client_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)));
}
