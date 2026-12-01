using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class RestExtractorTests
{
    [Fact]
    public void Extracts_Resource_Name_And_Route_Prefix()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet] public ActionResult<int> List() => 0;
            }
            """);

        Assert.Equal("Widgets", resource.Name);
        Assert.Equal("widgets", resource.RoutePrefix);
    }

    [Fact]
    public void Extracts_Get_Operation_With_Path_Parameter_From_Route_Template()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Test;
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet("{id:guid}")]
                public Task<ActionResult<string>> Get(System.Guid id, CancellationToken ct) => Task.FromResult<ActionResult<string>>("");
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal("Get", op.Name);
        Assert.Equal(RestMethod.Get, op.Method);
        Assert.Equal("{id:guid}", op.Path);
        var p = Assert.Single(op.Parameters);  // CancellationToken stripped
        Assert.Equal("id", p.Name);
        Assert.Equal(RestParameterLocation.Path, p.Location);
    }

    [Fact]
    public void Extracts_Post_Operation_With_Body_From_Complex_Parameter_Without_FromBody()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record CreateRequest(string Name);
            public sealed record CreatedResponse(System.Guid Id);
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpPost]
                public Task<ActionResult<CreatedResponse>> Create(CreateRequest request) => Task.FromResult<ActionResult<CreatedResponse>>(default!);
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal(RestMethod.Post, op.Method);
        Assert.NotNull(op.Body);
        Assert.Empty(op.Parameters);
    }

    [Fact]
    public void Extracts_FromBody_Explicit_Annotation()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Update(string Value);
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpPut("{id:guid}")]
                public ActionResult Put(System.Guid id, [FromBody] Update update) => Ok();
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.NotNull(op.Body);
        Assert.Single(op.Parameters);   // id only — update went to body
    }

    [Fact]
    public void Extracts_FromQuery_For_Primitive_Get_Parameters_Without_Annotation()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet]
                public ActionResult<int> List(int pageSize = 20, string? cursor = null) => 0;
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal(2, op.Parameters.Count);
        Assert.All(op.Parameters, p => Assert.Equal(RestParameterLocation.Query, p.Location));
        Assert.False(op.Parameters[0].IsRequired);  // has default
        Assert.False(op.Parameters[1].IsRequired);
        Assert.True(op.Parameters[1].IsNullable);
    }

    [Fact]
    public void Skips_Methods_Without_Http_Attribute()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("api")]
            public sealed class WidgetsController : ControllerBase
            {
                public string Helper() => "x";
                [HttpGet] public ActionResult<int> List() => 0;
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal("List", op.Name);
    }

    [Fact]
    public void Untyped_IActionResult_Returns_200_With_An_Untyped_Body()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("api")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet] public IActionResult Get() => Ok();
            }
            """);

        var op = Assert.Single(resource.Operations);
        var resp = Assert.Single(op.Responses);
        Assert.Equal(200, resp.StatusCode);
        // A body of a type nobody declares (#267), which may be absent.
        Assert.Equal(PrimitiveKind.Object, Assert.IsType<PrimitiveRef>(resp.Type).Kind);
        Assert.True(resp.IsBodyOptional);
    }

    [Theory]
    [InlineData("public void Delete() { }")]
    [InlineData("public Task Delete() => Task.CompletedTask;")]
    [InlineData("public ValueTask Delete() => default;")]
    public void An_Action_Without_A_Result_Answers_200_Without_A_Body(string action)
    {
        // #213: MVC answers such an action with 200 and an empty body (VoidActionStatusTests).
        // It was typed 204, which is what NoContent() answers, so next to a second arm the real
        // answer matched none and arrived in the catch-all arm.
        var resource = ExtractFirst($$"""
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            [ApiController, Route("api")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpDelete] {{action}}
            }
            """);

        var op = Assert.Single(resource.Operations);
        var resp = Assert.Single(op.Responses);
        Assert.Equal(200, resp.StatusCode);
        Assert.Null(resp.Type);
    }

    [Fact]
    public void An_Action_Without_A_Result_Under_Authorize_Has_A_200_Arm_Next_To_The_Derived_One()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            [ApiController, Authorize, Route("api")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpPost] public Task Reindex() => Task.CompletedTask;
            }
            """);

        Assert.Equal([200, 401], Assert.Single(resource.Operations).Responses.Select(r => r.StatusCode));
    }

    [Fact]
    public void Results_Union_Produces_Multiple_Responses_2xx_First()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record ItemDto(string Name);
            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")]
                public Task<Results<Ok<ItemDto>, NotFound, BadRequest<string>>> Get(string id) => default!;
            }
            """);

        // 2xx first, then ascending status (ADR 0017) — independent of type-argument order.
        var op = Assert.Single(resource.Operations);
        Assert.Equal(3, op.Responses.Count);
        Assert.Equal(200, op.Responses[0].StatusCode);
        Assert.NotNull(op.Responses[0].Type);           // Ok<ItemDto> → ItemDto
        Assert.Equal(400, op.Responses[1].StatusCode);
        Assert.NotNull(op.Responses[1].Type);           // BadRequest<string> → string
        Assert.Equal(404, op.Responses[2].StatusCode);
        Assert.Null(op.Responses[2].Type);
    }

    [Fact]
    public void Bare_Ok_Of_T_Produces_Single_200_Response()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record Dto(int X);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet] public Ok<Dto> Get() => default!;
            }
            """);
        var op = Assert.Single(resource.Operations);
        var resp = Assert.Single(op.Responses);
        Assert.Equal(200, resp.StatusCode);
        Assert.NotNull(resp.Type);
    }

    [Fact]
    public void Bare_NoContent_Produces_204_With_Null_Type()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpDelete("{id}")] public NoContent Delete(string id) => default!;
            }
            """);
        var op = Assert.Single(resource.Operations);
        var resp = Assert.Single(op.Responses);
        Assert.Equal(204, resp.StatusCode);
        Assert.Null(resp.Type);
    }

    [Fact]
    public void ActionResult_Of_T_Still_Produces_Single_200_Response()
    {
        // existing behavior — this should already pass
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Dto(int X);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet] public ActionResult<Dto> Get() => default!;
            }
            """);
        var op = Assert.Single(resource.Operations);
        var resp = Assert.Single(op.Responses);
        Assert.Equal(200, resp.StatusCode);
    }

    // I2 — TDD: duplicate status codes are deduplicated in the extractor

    [Fact]
    public void Duplicate_Status_Codes_In_Results_Union_Are_Deduplicated()
    {
        // Results<Ok<string>, Ok<int>> — both Ok variants map to status 200.
        // The extractor must return exactly one response per distinct status code.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet]
                public Task<Results<Ok<string>, Ok<int>>> Get() => default!;
            }
            """);

        var op = Assert.Single(resource.Operations);
        // Two responses with status 200 would produce a non-compiling .NET union with duplicate
        // record names. Since ADR 0017 they merge into one arm carrying both bodies.
        var ok = Assert.Single(op.Responses);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal(2, ok.BodyTypes.Count);
    }

    // P1b — StatusCodeHttpResult drop

    [Fact]
    public void StatusCodeHttpResult_In_Union_Is_Dropped_Not_Status_0()
    {
        // StatusCodeHttpResult (returned by TypedResults.StatusCode(429)) has no static status code;
        // it must be dropped (null from MapHttpResult) rather than emitting {StatusCode: 0}.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record TaskDto(string Id);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpPost]
                public Task<Results<Accepted<TaskDto>, NotFound, StatusCodeHttpResult, InternalServerError>> Run()
                    => default!;
            }
            """);

        var op = Assert.Single(resource.Operations);
        // StatusCodeHttpResult is dropped; exactly 3 responses (202, 404, 500).
        Assert.Equal(3, op.Responses.Count);
        Assert.Contains(op.Responses, r => r.StatusCode == 202);
        Assert.Contains(op.Responses, r => r.StatusCode == 404);
        Assert.Contains(op.Responses, r => r.StatusCode == 500);
        // No response with StatusCode <= 0.
        Assert.DoesNotContain(op.Responses, r => r.StatusCode <= 0);
    }

    // P0b — [controller] token resolution
    [Fact]
    public void Controller_Token_Resolved_LowercaseUrls_False()
    {
        // With LowercaseUrls=false (default), [controller] → class name minus "Controller" suffix.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("api/[controller]")]
            public sealed class OrderHistoryController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 0;
            }
            """, lowercaseUrls: false);

        Assert.Equal("api/OrderHistory", resource.RoutePrefix);
    }

    [Fact]
    public void Controller_Token_Resolved_LowercaseUrls_True()
    {
        // With LowercaseUrls=true, the controller segment is lowercased.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("api/[controller]")]
            public sealed class OrderHistoryController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 0;
            }
            """, lowercaseUrls: true);

        Assert.Equal("api/orderhistory", resource.RoutePrefix);
    }

    [Fact]
    public void Route_Param_Placeholder_CamelCase_Preserved_When_LowercaseUrls_True()
    {
        // {accountId} must never be lowercased to {accountid}, even when LowercaseUrls=true.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("api/[controller]")]
            public sealed class OrderHistoryController : ControllerBase
            {
                [HttpGet("{accountId:guid}")]
                public ActionResult<int> Get(System.Guid accountId) => 0;
            }
            """, lowercaseUrls: true);

        var op = Assert.Single(resource.Operations);
        // The route param name must remain camelCase.
        Assert.Contains("{accountId", op.Path);
    }

    // P1b — ValidationProblem maps to 400 (class name in ASP.NET Core 8+; earlier versions used ValidationProblemHttpResult)

    [Fact]
    public void ValidationProblemHttpResult_MapsTo400()
    {
        // ValidationProblem (Microsoft.AspNetCore.Http.HttpResults.ValidationProblem) always signals
        // an HTTP 400 validation failure. The type was named ValidationProblemHttpResult in older
        // versions; ASP.NET Core 8+ shortened it to ValidationProblem.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record ItemDto(string Name);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpPost]
                public Task<Results<Ok<ItemDto>, ValidationProblem>> Create(ItemDto dto) => default!;
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal(2, op.Responses.Count);
        Assert.Equal(200, op.Responses[0].StatusCode);
        var badResponse = Assert.Single(op.Responses, r => r.StatusCode == 400);
        Assert.Equal(400, badResponse.StatusCode);
    }

    // P1b — ProblemHttpResult is dropped (dynamic status code, cannot be statically mapped)

    [Fact]
    public void ProblemHttpResult_IsDropped()
    {
        // ProblemHttpResult (from TypedResults.Problem()) has a dynamic status code;
        // it must be dropped from the union rather than emitted as status 400 or 0.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using System.Threading.Tasks;
            namespace Test;
            public sealed record ItemDto(string Name);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet("{id}")]
                public Task<Results<Ok<ItemDto>, NotFound, ProblemHttpResult>> Get(string id) => default!;
            }
            """);

        var op = Assert.Single(resource.Operations);
        // ProblemHttpResult is dropped; only Ok<ItemDto> (200) and NotFound (404) remain.
        Assert.Equal(2, op.Responses.Count);
        Assert.Contains(op.Responses, r => r.StatusCode == 200);
        Assert.Contains(op.Responses, r => r.StatusCode == 404);
        // No arm from ProblemHttpResult (must not produce status 400 or anything else).
        Assert.DoesNotContain(op.Responses, r => r.StatusCode == 400);
    }

    // Method-level filter attributes — per-action scoping (co-dev fix).
    // A [ClientExclude] on a single controller ACTION must omit only that action for the
    // targeted target, while the sibling action AND the class stay included; a different
    // target keeps the excluded action.

    [Fact]
    public void Method_Level_ClientExclude_Omits_Only_That_Action_For_Targeted_Target()
    {
        const string source = """
            using SignWeave;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("messages")]
            public sealed class MessagesController : ControllerBase
            {
                [HttpGet] public ActionResult<int> List() => 0;

                [HttpPost("{id}/uses")]
                [ClientExclude(Targets = new[] { "vue" })]
                public ActionResult RecordUse(int id) => Ok();
            }
            """;

        // Target "vue": the excluded action is gone; the sibling action + the class remain.
        var vue = ExtractForTarget(source, "vue");
        Assert.NotNull(vue);                       // the class itself stays included
        Assert.Equal("Messages", vue!.Name);
        var op = Assert.Single(vue.Operations);    // only the sibling survives
        Assert.Equal("List", op.Name);
        Assert.DoesNotContain(vue.Operations, o => o.Name == "RecordUse");

        // A different target ("dotnet"): the excluded action is kept.
        var dotnet = ExtractForTarget(source, "dotnet");
        Assert.NotNull(dotnet);
        Assert.Equal(2, dotnet!.Operations.Count);
        Assert.Contains(dotnet.Operations, o => o.Name == "RecordUse");
        Assert.Contains(dotnet.Operations, o => o.Name == "List");
    }

    [Fact]
    public void Extracts_Obsolete_On_Action_With_Message()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet]
                [System.Obsolete("Use ListV2 instead.")]
                public ActionResult<int> List() => 0;

                [HttpGet("v2")]
                public ActionResult<int> ListV2() => 0;
            }
            """);

        var list = Assert.Single(resource.Operations, o => o.Name == "List");
        Assert.NotNull(list.Obsolete);
        Assert.Equal("Use ListV2 instead.", list.Obsolete!.Message);
        Assert.False(list.Obsolete.IsError);
        Assert.Null(Assert.Single(resource.Operations, o => o.Name == "ListV2").Obsolete);
    }

    [Fact]
    public void Extracts_Obsolete_Error_Flag_And_Bare_Attribute()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet]
                [System.Obsolete("Gone for good.", true)]
                public ActionResult<int> Hard() => 0;

                [HttpGet("bare")]
                [System.Obsolete]
                public ActionResult<int> Bare() => 0;
            }
            """);

        var hard = Assert.Single(resource.Operations, o => o.Name == "Hard");
        Assert.Equal("Gone for good.", hard.Obsolete!.Message);
        Assert.True(hard.Obsolete.IsError);

        var bare = Assert.Single(resource.Operations, o => o.Name == "Bare");
        Assert.NotNull(bare.Obsolete);
        Assert.Null(bare.Obsolete!.Message);
        Assert.False(bare.Obsolete.IsError);
    }

    // ── helpers ──

    private static RestResource? ExtractForTarget(string source, string target)
    {
        var compilation = CompilationFixture.Build(source);
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var discovery = Discovery.Run(compilation);
        var controller = Assert.Single(discovery.Controllers);
        return RestExtractor.Extract(controller, new TypeRegistry(), new FilterContext(target, null));
    }

    // #123: an action template starting with "/" or "~/" is absolute in ASP.NET Core attribute
    // routing — it replaces the controller's [Route] prefix instead of being appended to it.
    [Theory]
    [InlineData("[Route(\"api/v1\")]", "/orders/{id}/note", "/orders/{id}/note")]
    [InlineData("[Route(\"api/v1\")]", "~/orders/{id}/note", "/orders/{id}/note")]
    [InlineData("[Route(\"api/v1\")]", "orders/{id}/note", "orders/{id}/note")]
    [InlineData("", "/orders/{id}/note", "/orders/{id}/note")]
    [InlineData("[Route(\"api/v1\")]", "~/", "/")]
    public void Absolute_Action_Templates_Are_Kept_Absolute(string controllerRoute, string template, string expectedPath)
    {
        var resource = ExtractFirst($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            {{controllerRoute}}
            public sealed class OrdersController : ControllerBase
            {
                [HttpPut("{{template}}")] public IActionResult SetNote(string id) => NoContent();
            }
            """);

        var op = Assert.Single(resource.Operations);
        Assert.Equal(expectedPath, op.Path);
        if (expectedPath.Contains("{id}", StringComparison.Ordinal))
            Assert.Equal(RestParameterLocation.Path, Assert.Single(op.Parameters).Location);
    }

    [Fact]
    public void Absolute_Action_Template_Is_Lowercased_Like_Any_Literal_Segment()
    {
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("Api/[controller]")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("~/Orders/{OrderId}/Note")] public IActionResult GetNote(string orderId) => NoContent();
            }
            """, lowercaseUrls: true);

        Assert.Equal("/orders/{OrderId}/note", Assert.Single(resource.Operations).Path);
    }

    // #153: a placeholder is more than {name} and {name:constraint}. The parameter behind a
    // catch-all, optional or default-valued placeholder used to fall through to the query.
    [Theory]
    [InlineData("files/{*path}", "string path")]
    [InlineData("files/{**path}", "string path")]
    [InlineData("files/{*path:minlength(1)}", "string path")]
    [InlineData("opt/{id?}", "string? id = null")]
    [InlineData("opt/{id:int?}", "int? id = null")]
    [InlineData("def/{page=1}", "int page")]
    [InlineData("def/{page:int=1}", "int page")]
    public void A_Catch_All_Optional_Or_Default_Valued_Placeholder_Is_A_Path_Parameter(string template, string parameter)
    {
        var resource = ExtractFirst($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("{{template}}")] public ActionResult<string> Get({{parameter}}) => "";
            }
            """);

        var p = Assert.Single(Assert.Single(resource.Operations).Parameters);
        Assert.Equal(RestParameterLocation.Path, p.Location);
    }

    [Theory]
    // The controller's [Route] prefix has placeholders too …
    [InlineData("{id}", RestParameterLocation.Path)]
    // … unless the action's template is absolute and replaces the prefix (#123).
    [InlineData("/items/{id}", RestParameterLocation.Query)]
    public void A_Placeholder_In_The_Controller_Prefix_Is_A_Path_Parameter(string actionTemplate, RestParameterLocation expected)
    {
        var resource = ExtractFirst($$"""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("tenants/{tenantId}/items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{{actionTemplate}}")] public ActionResult<string> Get(System.Guid tenantId, string id) => "";
            }
            """);

        var parameters = Assert.Single(resource.Operations).Parameters;
        Assert.Equal(expected, parameters.Single(p => p.Name == "tenantId").Location);
        Assert.Equal(RestParameterLocation.Path, parameters.Single(p => p.Name == "id").Location);
    }

    [Fact]
    public void A_Placeholder_Matches_Its_Parameter_Whatever_The_Case()
    {
        // ASP.NET Core matches route values to parameters case-insensitively.
        var resource = ExtractFirst("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController]
            [Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{OrderId}")] public ActionResult<string> Get(string orderId) => "";
            }
            """);

        var p = Assert.Single(Assert.Single(resource.Operations).Parameters);
        Assert.Equal(RestParameterLocation.Path, p.Location);
    }

    private static RestResource ExtractFirst(string source, bool lowercaseUrls = false)
    {
        var compilation = CompilationFixture.Build(source);
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var discovery = Discovery.Run(compilation);
        var controller = Assert.Single(discovery.Controllers);

        var config = lowercaseUrls
            ? new SignWeaveConfig { RouteOptions = new RouteOptions { LowercaseUrls = true } }
            : null;

        return RestExtractor.Extract(controller, new TypeRegistry(), new FilterContext("typescript", config), lowercaseUrls)!;
    }
}
