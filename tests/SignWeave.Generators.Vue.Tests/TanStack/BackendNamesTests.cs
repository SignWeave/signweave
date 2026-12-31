using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests.TanStack;

/// <summary>
/// #362, #371: what the generated files import and declare for handled responses, the hooks
/// and TanStack's error type (handledArm, HttpResponse, read$…, DefaultError, isHandled, handled,
/// ResponseContext, SetByYourAdapter) renames nothing of a backend: a parameter, a member of a
/// Variables type, a query key and a schema type keep the names they had before. The expected
/// lines are what the generator wrote before these changes.
/// </summary>
public sealed class BackendNamesTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Mvc;

        namespace Lantern.Models
        {
            public sealed record HttpResponse(int Code);
            public sealed record DefaultError(string Why);
            public sealed record ResponseContext(string Ctx);
            public sealed record HandledOr(bool Yes);
            public sealed record SetByYourAdapter(bool Yes);
        }

        namespace Lantern.Controllers
        {
            using Lantern.Models;

            [ApiController, Route("api/beacon"), Authorize]
            public sealed class BeaconController : ControllerBase
            {
                [HttpGet("a")] public ActionResult<HttpResponse> HandledArm([FromQuery] int response, [FromQuery] string handledArm) => new HttpResponse(1);
                [HttpGet("b")] public ActionResult<DefaultError> IsHandled([FromQuery] DefaultError? x) => new DefaultError("x");
                [HttpPost("c")] public ActionResult<ResponseContext> MarkHandled(HandledOr body) => new ResponseContext("c");
                [HttpPost("g")] public ActionResult<int> Mut([FromQuery] string handledArm, [FromBody] HandledOr body) => 1;
                [HttpGet("h/{handled}/{isHandled}/{markHandled}")] public ActionResult<SetByYourAdapter> Handled(string handled, string isHandled, string markHandled) => new SetByYourAdapter(true);
            }

            [ApiController, Route("api/read")]
            public sealed class ReadController : ControllerBase
            {
                [HttpGet("beacon")] public ActionResult<int> Beacon() => 1;
                [HttpGet("x")] public ActionResult<int> BeaconHandledArm() => 1;
            }

            [ApiController, Route("api/beaconread")]
            public sealed class BeaconReadController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
            }
        }
        """;

    private static readonly Lazy<IReadOnlyList<SignWeave.Generators.TypeScript.EmittedFile>> Files = new(() =>
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Backend), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Lantern",
            Target = "vue",
        }).Model;
        return VueGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    });

    private static string File(string path) => Files.Value.Single(file => file.RelativePath == path).Contents;

    [Fact]
    public void Parameters_Variables_And_Keys_Keep_Their_Names()
    {
        var rest = File("rest-client.ts");
        var queries = File("queries.ts");

        Assert.Contains("import type { DefaultError, HandledOr, HttpResponse, ResponseContext, SetByYourAdapter, ValidationProblemDetails } from \"./schema\";", rest, StringComparison.Ordinal);
        Assert.Contains("    handledArm(params: BeaconHandledArmParams, options?: RequestOptions): Promise<ApiResponse<200, HttpResponse> | ", rest, StringComparison.Ordinal);
        Assert.Contains("    mut(body: HandledOr, params: BeaconMutParams, options?: RequestOptions): Promise<", rest, StringComparison.Ordinal);
        Assert.Contains("    handled(handled: string, isHandled: string, markHandled: string, options?: RequestOptions): Promise<ApiResponse<200, SetByYourAdapter> | ", rest, StringComparison.Ordinal);
        Assert.Contains("export interface BeaconHandledArmParams {\n    response: number;\n    handledArm: string;\n}\n", rest, StringComparison.Ordinal);
        Assert.Contains("function target$beacon$handledArm(params: BeaconHandledArmParams) {", rest, StringComparison.Ordinal);

        Assert.Contains("import type { DefaultError, HandledOr } from \"./schema\";", queries, StringComparison.Ordinal);
        Assert.Contains("    handledArm: (params: BeaconHandledArmParams) => [\"lantern\", \"beacon\", \"handledArm\", { response: params?.response, handledArm: params?.handledArm }] as const,", queries, StringComparison.Ordinal);
        Assert.Contains("    handled: (handled: string, isHandled: string, markHandled: string) => [\"lantern\", \"beacon\", \"handled\", { handled, isHandled, markHandled }] as const,", queries, StringComparison.Ordinal);
        Assert.Contains("export interface BeaconMutVariables {\n    body: HandledOr;\n    handledArm: string;\n}", queries, StringComparison.Ordinal);
        Assert.Contains("(variables: BeaconMutVariables) => ok$(rest$.beacon.mut(variables.body, { handledArm: variables.handledArm }))", queries, StringComparison.Ordinal);
        Assert.DoesNotContain("handledArm_", rest + queries, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Output_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)));
}
