using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #162: the REST client compiles whatever an action's parameters are called. A method declares
/// names of its own (<c>response</c>, the request body, the adapter it closes over), and a
/// parameter may be a word TypeScript reserves.
/// </summary>
public sealed class RestClientNameTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp;

            public sealed record ItemDto(int Id);

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("a/{response}")] public ActionResult<ItemDto> ByResponse(string response) => default!;
                [HttpGet("b/{adapter}")] public ActionResult<ItemDto> ByAdapter(string adapter, [FromQuery] string response) => default!;
                [HttpGet("c/{id}")] public ActionResult<ItemDto> Plain(string id) => default!;
                [HttpPost("d")] public ActionResult<ItemDto> WithBody([FromQuery] string body, [FromQuery] string form, [FromBody] ItemDto dto) => default!;
                [HttpPost("e")] public ActionResult<ItemDto> WithForm(IFormFile file, [FromQuery] string form, [FromQuery] string __form, [FromQuery] string __value) => default!;
                [HttpGet("f")] public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Multi([FromQuery] string response, [FromQuery] string __body, [FromQuery] string __text) => default!;
                [HttpGet("g")] public FileContentHttpResult Download([FromQuery] string fileResponse, [FromQuery] string response) => default!;
                [HttpGet("l/{options}")] public ActionResult<ItemDto> ByOptions(string options, [FromQuery] string __options) => default!;
                [HttpPost("m")] public ActionResult<ItemDto> BodyAndOptions([FromBody] ItemDto dto, [FromQuery] string? options = null) => default!;
                [HttpDelete("h")] public IActionResult Remove([FromQuery] string ApiError) => default!;

                [HttpGet("i/{delete}")]
                public ActionResult<ItemDto> Reserved(
                    string delete, [FromQuery] string function, [FromQuery] string @default, [FromQuery] string @class,
                    [FromQuery] string export, [FromQuery] string import, [FromQuery] string @new, [FromQuery] string @in,
                    [FromQuery] string var, [FromQuery] string let, [FromQuery] string yield, [FromQuery] string await,
                    [FromQuery] string arguments, [FromQuery] string eval, [FromQuery] string @enum, [FromQuery] string @typeof,
                    [FromQuery] string with, [FromQuery] string debugger, [FromQuery] string @static, [FromQuery] string package)
                    => default!;

                [HttpGet("j")] public ActionResult<ItemDto> Globals([FromQuery] string String, [FromQuery] string JSON, [FromQuery] string undefined) => default!;
                [HttpGet("k")] public ActionResult<ItemDto> ByHeader([FromHeader] string adapter, [FromHeader] string response, [FromQuery] string q) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Client => Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

    [TypeScriptFact]
    public void The_Client_Type_Checks_For_Every_Parameter_Name()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)));

    [Fact]
    public void The_Methods_Own_Response_Steps_Aside_For_A_Parameter_Named_Response()
    {
        Assert.Contains("async byResponse(response: string, options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", Client);
        Assert.Contains("const __response = await adapter.request({", Client);
        Assert.Contains("path: `/things/a/${pathSegment(\"response\", response)}`,", Client);
    }

    [Fact]
    public void A_Parameter_Named_Adapter_Does_Not_Hide_The_Adapter()
    {
        // The factory keeps its adapter under a second name for the one method that hides it.
        Assert.Contains("const __adapter = adapter;", Client);
        Assert.Contains("async byAdapter(adapter: string, response: string, options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", Client);
        Assert.Contains("const __response = await __adapter.request({", Client);
    }

    [Fact]
    public void A_Method_Without_Such_A_Parameter_Is_Generated_As_Before()
    {
        var plain = Method("plain");

        Assert.Contains("const response = await adapter.request({", plain);
        Assert.DoesNotContain("__", plain);
    }

    [Fact]
    public void The_Methods_Own_Names_Step_Aside_For_A_Header_Parameter_Too()
    {
        // A header parameter is a parameter of the generated method (#240), behind the others.
        var byHeader = Method("byHeader");

        Assert.StartsWith("async byHeader(q: string, adapter: string, response: string, options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", byHeader);
        Assert.Contains("const __response = await __adapter.request({", byHeader);
        Assert.Contains(
            "headers: { ...requestHeader(\"adapter\", \"adapter\", adapter == null ? undefined : String(adapter)), "
            + "...requestHeader(\"response\", \"response\", response == null ? undefined : String(response)) },",
            Client);
    }

    [Fact]
    public void The_Methods_Own_Options_Step_Aside_For_A_Parameter_Named_Options()
    {
        // #219: the per-call options are the last parameter whatever the action's are called.
        Assert.Contains("async byOptions(options: string, __options: string, ___options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", Client);
        Assert.Contains("path: `/things/l/${pathSegment(\"options\", options)}`,", Client);
        Assert.Contains("__options: __options == null ? undefined : String(__options),", Client);
        Assert.Contains("...(___options?.signal && { signal: ___options.signal }),", Client);

        Assert.Contains("async bodyAndOptions(body: ItemDto, options?: string | null, __options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", Client);
    }

    [Fact]
    public void A_Parameter_Named_Like_The_File_Helper_Steps_Aside()
    {
        Assert.Contains("async download(fileResponse_: string, response: string, options?: RequestOptions): Promise<ApiResponse<200, FileResponse> | UnexpectedResponse> {", Client);
        // The arm is read in a function of its own (#362), whose response hides no parameter.
        Assert.Contains("return handledArm$(__response, await read$things$download(__response), operation$things$download);", Client);
        Assert.Contains("case 200: return { status: 200, body: fileResponse(response) };", Client);
    }

    /// <summary>The text of one method of the factory.</summary>
    private static string Method(string name)
    {
        var method = Client[Client.IndexOf($"async {name}(", StringComparison.Ordinal)..];
        return method[..method.IndexOf("        },", StringComparison.Ordinal)];
    }

    [Fact]
    public void The_Request_Body_Steps_Aside_For_A_Parameter_Named_Body()
    {
        Assert.Contains("async withBody(body: string, form: string, __body: ItemDto, options?: RequestOptions): Promise<ApiResponse<200, ItemDto> | UnexpectedResponse> {", Client);
        Assert.Contains("body: JSON.stringify(__body),", Client);
        Assert.Contains("body: body == null ? undefined : String(body),", Client);
    }

    [Fact]
    public void A_Reserved_Word_Is_Renamed_In_The_Signature_And_Kept_As_The_Query_Key()
    {
        Assert.Contains("async reserved(delete_: string, function_: string, default_: string, class_: string,", Client);
        Assert.Contains("path: `/things/i/${pathSegment(\"delete\", delete_)}`,", Client);
        Assert.Contains("function: function_ == null ? undefined : String(function_),", Client);
        Assert.Contains("default: default_ == null ? undefined : String(default_),", Client);
    }
}
