using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #194, ADR 0032: an error body declared once for the whole API, as a response type added to
/// MVC's global filters or under <c>responses.global</c> in signweave.yaml, gives every operation
/// a global arm. A global 401 or 403 only gives its body to a derived arm (ADR 0018), and an arm
/// the action declares itself wins.
/// </summary>
public sealed class GlobalArmTests
{
    private const string Controller = """
        [ApiController, Route("orders")]
        public sealed class OrdersController : ControllerBase
        {
            [HttpGet("{id:int}")] public ActionResult<Order> Get(int id) => default!;
            [HttpDelete("{id:int}"), Authorize(Policy = "admin")] public NoContent Delete(int id) => default!;
            [HttpGet("mine"), Authorize] public ActionResult<Order[]> Mine() => default!;
            [HttpGet("open"), AllowAnonymous] public ActionResult<Order[]> Open() => default!;
            [HttpPost, ProducesResponseType<OwnError>(400)] public ActionResult<Order> Create(Order order) => default!;
            [HttpPut("{id}")] public Results<Ok<Order>, BadRequest<OwnError>> Replace(int id, Order order) => default!;
        }
        """;

    private const string Registration = """
        services.AddControllers(options =>
        {
            options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(StatusCodes.Status401Unauthorized));
            options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(403));
            options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500));
        });
        """;

    private static ExtractionResult Extract(string registration, string controller = Controller, SignWeaveConfig? config = null, string helpers = "", string? library = null)
    {
        var compilation = Compile(library, $$"""
            using System;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.Filters;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed record ErrorInfo(string Code);
            public sealed record OwnError(int Reason);
            public sealed record OtherError(string Why);
            public sealed record Order(int Id);
            public sealed record Envelope<T>(T Value);

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    {{registration}}
                }

                {{helpers}}
            }

            {{controller}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = config,
        });
    }

    private static Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compile(string? library, string source)
        => library is null ? CompilationFixture.Build(source) : CompilationFixture.BuildWithProjectReference(library, source);

    /// <summary>The arms of an operation as <c>status:Body</c>, <c>?</c> behind an optional body.</summary>
    private static string[] Arms(ExtractionResult result, string operation)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses
            .Select(r => r.BodyTypes.Count == 0
                ? r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(Name))}{(r.IsBodyOptional ? "?" : "")}")
            .ToArray();

    private static string Name(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..],
        ArrayTypeRef array => Name(array.Element) + "[]",
        _ => type.ToString()!,
    };

    [Fact]
    public void A_Global_Response_Type_Filter_Gives_Every_Operation_Its_Arms()
    {
        var result = Extract(Registration);

        // No authorization: the global 401 and 403 add nothing.
        Assert.Equal(["200:Order", "400:ErrorInfo", "500:ErrorInfo"], Arms(result, "Get"));
        Assert.Equal(["200:Order[]", "400:ErrorInfo", "500:ErrorInfo"], Arms(result, "Open"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
        // Only the actions that declare a 400 of their own report SW2004 (#261).
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004" && d.Subject is "Orders.Get" or "Orders.Open");
    }

    [Fact]
    public void A_Global_401_Or_403_Types_The_Derived_Arm_And_Adds_None()
    {
        var result = Extract(Registration);

        // The derived arms get the declared body: it is the body, not an optional one.
        Assert.Equal(["204", "400:ErrorInfo", "401:ErrorInfo", "403:ErrorInfo", "500:ErrorInfo"], Arms(result, "Delete"));
        // [Authorize] alone derives 401 only, so the global 403 has no arm to type.
        Assert.Equal(["200:Order[]", "400:ErrorInfo", "401:ErrorInfo", "500:ErrorInfo"], Arms(result, "Mine"));
    }

    [Fact]
    public void An_Arm_The_Action_Declares_Itself_Joins_The_Global_One()
    {
        var result = Extract(Registration);

        // An annotation on the action, and the return type (#261): the action writes its body,
        // the middleware the global one, and MVC's model validation its own for these actions
        // with a body (ADR 0035). A client tells the three apart (#269), so no SW2004.
        Assert.Equal(["200:Order", "400:OwnError|ErrorInfo|ValidationProblemDetails", "500:ErrorInfo"], Arms(result, "Create"));
        Assert.Equal(["200:Order", "400:OwnError|ErrorInfo|ValidationProblemDetails", "500:ErrorInfo"], Arms(result, "Replace"));
        Assert.Equal("ValidationProblemDetails:member errors, OwnError:member reason, ErrorInfo:member code", Forms(result, "Create", 400));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void An_Annotation_On_The_Controller_Joins_Too()
    {
        var result = Extract(Registration, """
            [ApiController, Route("orders"), ProducesResponseType<OwnError>(500)]
            public sealed class OrdersController : ControllerBase
            { [HttpGet] public ActionResult<Order> Get() => default!; }
            """);

        Assert.Equal(["200:Order", "400:ErrorInfo", "500:OwnError|ErrorInfo"], Arms(result, "Get"));
        Assert.Equal("OwnError:member reason, ErrorInfo:member code", Forms(result, "Get", 500));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void An_Own_Arm_With_The_Global_Body_Is_One_Arm_Without_A_Warning()
    {
        var result = Extract(Registration, """
            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id:int}")] public Results<Ok<Order>, BadRequest<ErrorInfo>> Get(int id) => default!;
                [HttpGet("all"), ProducesResponseType<ErrorInfo>(500)] public ActionResult<Order[]> All() => default!;
            }
            """);

        Assert.Equal(["200:Order", "400:ErrorInfo", "500:ErrorInfo"], Arms(result, "Get"));
        Assert.Equal(["200:Order[]", "400:ErrorInfo", "500:ErrorInfo"], Arms(result, "All"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void An_Own_Arm_Without_A_Body_Gets_The_Global_Body_As_An_Optional_One()
    {
        // The action answers 500 without a body, the middleware with the global one.
        var result = Extract(Registration, """
            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id:int}")] public Results<Ok<Order>, InternalServerError> Get(int id) => default!;
                [HttpGet("all"), ProducesResponseType(typeof(void), 500)] public ActionResult<Order[]> All() => default!;
            }
            """);

        Assert.Equal(["200:Order", "400:ErrorInfo", "500:ErrorInfo?"], Arms(result, "Get"));
        Assert.Equal(["200:Order[]", "400:ErrorInfo", "500:ErrorInfo?"], Arms(result, "All"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void An_Own_Arm_The_Framework_Writes_A_ProblemDetails_Into_Keeps_It_Next_To_The_Global_Body()
    {
        // Under [ApiController] MVC writes a ProblemDetails into BadRequest() (its client error
        // mapping), and an annotation without a type means that body (ADR 0019); the middleware
        // writes the global one for the same operation.
        var result = Extract(Registration, """
            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id:int}")] public BadRequestResult Get(int id) => default!;
                [HttpGet("all"), ProducesResponseType<Order[]>(200), ProducesResponseType(400)] public IActionResult All() => default!;
            }
            """);

        Assert.Equal(["400:ProblemDetails|ErrorInfo?", "500:ErrorInfo"], Arms(result, "Get"));
        Assert.Equal(["200:Order[]", "400:ProblemDetails|ErrorInfo", "500:ErrorInfo"], Arms(result, "All"));
    }

    [Fact]
    public void A_Global_Declaration_Without_A_Body_Leaves_The_Own_Arm_As_It_Is()
    {
        var result = Extract(
            "services.AddControllers(options => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 500)));",
            """
            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            { [HttpGet] public Results<Ok<Order>, InternalServerError<OwnError>> Get() => default!; }
            """);

        Assert.Equal(["200:Order", "500:OwnError"], Arms(result, "Get"));
    }

    [Fact]
    public void A_Derived_Arm_With_A_Global_Body_Is_An_Empty_Arm_Of_The_Action()
    {
        // The action can answer 401 and 403 itself, without a body. The middleware answers the
        // same statuses for the same operation with the global body, and the action's arms
        // declare none of their own, so the status has the global body.
        var result = Extract(Registration, """
            [ApiController, Route("orders"), Authorize(Roles = "admin")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet] public Results<Ok<Order>, UnauthorizedHttpResult, ForbidHttpResult> Get() => default!;
                [HttpPost, ProducesResponseType<OwnError>(403)] public ActionResult<Order> Create() => default!;
                [HttpGet("open"), AllowAnonymous] public Results<Ok<Order>, UnauthorizedHttpResult> Open() => default!;
            }
            """);

        Assert.Equal(["200:Order", "400:ErrorInfo", "401:ErrorInfo", "403:ErrorInfo", "500:ErrorInfo"], Arms(result, "Get"));
        // An arm with a body of its own is joined with the global body of the middleware's 403 (#261).
        Assert.Equal(["200:Order", "400:ErrorInfo", "401:ErrorInfo", "403:OwnError|ErrorInfo", "500:ErrorInfo"], Arms(result, "Create"));
        // Nothing is derived for an anonymous operation, so its own 401 is all there is: the
        // middleware that writes the global 401 never answers it.
        Assert.Equal(["200:Order", "400:ErrorInfo", "401", "500:ErrorInfo"], Arms(result, "Open"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    /// <summary>How a client tells the bodies of an arm apart (#269): <c>Type:test</c> per form, in order.</summary>
    private static string Forms(ExtractionResult result, string operation, int status)
        => string.Join(", ", result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.Single(r => r.StatusCode == status).Forms!
            .Select(f => Name(f.Type) + ":" + f.Test switch
            {
                null => "default",
                JsonKindTest kinds => "kind " + kinds.Kinds,
                MemberTest member => "member " + member.Member,
                MemberValuesTest values => "values " + values.Member,
                ProblemContentTypeTest => "problem",
                _ => "?",
            }));

    [Theory]
    [InlineData("new ProducesResponseTypeAttribute(typeof(ErrorInfo), 202)")]
    [InlineData("new ProducesResponseTypeAttribute<ErrorInfo>(200)")]
    [InlineData("new ProducesResponseTypeAttribute(typeof(ErrorInfo), 302)")]
    public void A_Global_Arm_Is_For_Error_Statuses_Only(string filter)
    {
        // A global success status would give every operation a second success arm with a
        // required body. What an operation answers on success is its own business.
        var result = Extract($"services.AddControllers(o => {{ o.Filters.Add({filter}); o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(500)); }});");

        Assert.Equal(["200:Order", "500:ErrorInfo"], Arms(result, "Get"));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("responses.global", warning.Subject);
        Assert.Contains("400 to 599", warning.Message);
    }

    [Fact]
    public void A_Filter_Added_Under_A_Condition_Is_Applied()
    {
        // The condition is not evaluated (a documented limit, ADR 0032).
        var result = Extract("var strict = Environment.GetEnvironmentVariable(\"STRICT\") is not null; services.AddControllers(o => { if (strict) o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(400)); });");

        Assert.Equal(["200:Order", "400:ErrorInfo"], Arms(result, "Get"));
    }

    [Fact]
    public void The_Type_Is_Extracted_Although_No_Action_Names_It()
    {
        var result = Extract(Registration);

        var apiError = Assert.Single(result.Model.Types, t => t.Name == "ErrorInfo");
        Assert.IsType<RecordType>(apiError);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Theory]
    [InlineData("services.AddControllersWithViews(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));")]
    [InlineData("services.AddMvc(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));")]
    [InlineData("services.AddControllers(); services.Configure<MvcOptions>(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(400)));")]
    [InlineData("services.AddControllers().AddMvcOptions(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(400)));")]
    [InlineData("services.AddControllers(o => { o.Filters.Add(new ProducesResponseTypeAttribute(400) { Type = typeof(ErrorInfo) }); });")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(statusCode: 400, type: typeof(ErrorInfo))));")]
    // A helper the lambda calls is followed, as the JSON options detection follows one.
    [InlineData("services.AddControllers(o => AddErrors(o));")]
    [InlineData("services.AddControllers(o => { void Local(MvcOptions x) => x.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(400)); Local(o); });")]
    // Insert adds a filter as Add does.
    [InlineData("services.AddControllers(o => o.Filters.Insert(0, new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));")]
    // The collection under another name, and handed to a helper.
    [InlineData("services.AddControllers(o => { var filters = o.Filters; filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)); });")]
    [InlineData("services.AddControllers(o => AddTo(o.Filters));")]
    // A subclass whose arguments visibly are the type and the status.
    [InlineData("services.AddControllers(o => o.Filters.Add(new ErrorResponseAttribute(typeof(ErrorInfo), 400)));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new ErrorResponseAttribute(400, typeof(ErrorInfo))));")]
    public void Every_Way_To_Add_The_Global_Filter_Is_Read(string registration)
    {
        var result = Extract(registration, helpers: """
            private static void AddErrors(MvcOptions options) => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400));
            private static void AddTo(FilterCollection filters) => filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400));
            public sealed class ErrorResponseAttribute : ProducesResponseTypeAttribute
            {
                public ErrorResponseAttribute(Type body, int status) : base(body, status) { }
                public ErrorResponseAttribute(int status, Type body) : base(body, status) { }
            }
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");

        Assert.Equal(["200:Order", "400:ErrorInfo"], Arms(result, "Get"));
    }

    [Fact]
    public void Other_Global_Filters_Are_Not_Response_Types()
    {
        var result = Extract(
            "services.AddControllers(o => { o.Filters.Add(new Audit()); o.Filters.Add<Audit>(); o.Filters.Add(typeof(Audit)); });",
            helpers: "public sealed class Audit : IActionFilter { public void OnActionExecuting(ActionExecutingContext context) { } public void OnActionExecuted(ActionExecutedContext context) { } }");

        Assert.Equal(["200:Order"], Arms(result, "Get"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    [InlineData("var status = DateTime.Now.Year; services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), status)));")]
    [InlineData("var filter = Build(); services.AddControllers(o => o.Filters.Add(filter));")]
    [InlineData("var filter = Build(); services.AddControllers(o => o.Filters.Insert(0, filter));")]
    // A subclass that sets the type and the status itself: its constructor is not read.
    [InlineData("services.AddControllers(o => o.Filters.Add(new ServerErrorAttribute()));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new ServerErrorAttribute(\"x\")));")]
    public void A_Global_Response_Type_That_Cannot_Be_Read_Warns_And_Adds_Nothing(string registration)
    {
        var result = Extract(registration, helpers: """
            private static ProducesResponseTypeAttribute Build() => new(typeof(ErrorInfo), 400);
            public sealed class ServerErrorAttribute : ProducesResponseTypeAttribute
            {
                public ServerErrorAttribute() : base(typeof(ErrorInfo), 500) { }
                public ServerErrorAttribute(string note) : base(typeof(ErrorInfo), 500) { }
            }
            """);

        Assert.Equal(["200:Order"], Arms(result, "Get"));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("responses.global", warning.Subject);
        Assert.Contains("signweave.yaml", warning.Message);
    }

    [Fact]
    public void An_Untyped_Global_Error_Status_Takes_The_Default_Error_Body()
    {
        // As an annotation without a type does (ADR 0019): ProblemDetails under [ApiController].
        var result = Extract("services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(500)));");

        Assert.Equal(["200:Order", "500:ProblemDetails"], Arms(result, "Get"));
    }

    // ── The config key replaces detection ──

    private static SignWeaveConfig Config(string yaml) => ConfigLoader.Parse(yaml);

    [Fact]
    public void The_Config_Key_Declares_The_Same_And_Replaces_Detection()
    {
        var result = Extract(Registration, config: Config("""
            responses:
              global:
                - type: Test.OtherError
                  statuses: [401, 409]
            """));

        // Nothing of the detected filters is left: no 400, no 500, and 401 is OtherError.
        Assert.Equal(["200:Order", "409:OtherError"], Arms(result, "Get"));
        Assert.Equal(["204", "401:OtherError", "403", "409:OtherError"], Arms(result, "Delete"));
        Assert.Contains(result.Model.Types, t => t.Name == "OtherError");
        Assert.DoesNotContain(result.Model.Types, t => t.Name == "ErrorInfo");
    }

    [Fact]
    public void An_Empty_Config_List_Declares_That_There_Is_None()
    {
        var result = Extract(Registration, config: Config("""
            responses:
              global: []
            """));

        Assert.Equal(["200:Order"], Arms(result, "Get"));
    }

    [Fact]
    public void Without_The_Config_Key_Detection_Applies()
    {
        var result = Extract(Registration, config: Config("""
            routeOptions:
              lowercaseUrls: false
            """));

        Assert.Equal(["200:Order", "400:ErrorInfo", "500:ErrorInfo"], Arms(result, "Get"));
    }

    [Fact]
    public void A_Type_Name_The_Backend_Does_Not_Have_Is_A_Config_Warning()
    {
        var result = Extract("services.AddControllers();", config: Config("""
            responses:
              global:
                - type: Test.ErrorInf
                  statuses: [400]
                - type: Test.OtherError
                  statuses: [409]
            """));

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW5004");
        Assert.Equal("responses.global[0].type", warning.Subject);
        Assert.Contains("'Test.ErrorInf'", warning.Message);
        Assert.Contains("'Test.ErrorInfo'", warning.Message); // did you mean
        // The entry that names a type still applies.
        Assert.Equal(["200:Order", "409:OtherError"], Arms(result, "Get"));
    }

    [Fact]
    public void A_Generic_Type_Cannot_Be_Named_In_The_Config()
    {
        // The name of a generic type names its definition, which has no type arguments: the
        // arm would have a body of an unbound T.
        var result = Extract("services.AddControllers();", config: Config("""
            responses:
              global:
                - type: "System.Collections.Generic.List`1"
                  statuses: [400]
                - type: "Test.Envelope`1"
                  statuses: [500]
            """), helpers: "");

        Assert.Equal(["200:Order"], Arms(result, "Get"));
        Assert.Equal(
            ["responses.global[0].type", "responses.global[1].type"],
            result.Diagnostics.Where(d => d.Code == "SW5004").Select(d => d.Subject));
        Assert.All(result.Diagnostics.Where(d => d.Code == "SW5004"), d => Assert.Contains("generic", d.Message));
    }

    [Fact]
    public void A_Status_That_Is_No_Error_Status_Is_Not_Applied_From_The_Config_Either()
    {
        var config = Config("""
            responses:
              global:
                - type: Test.ErrorInfo
                  statuses: [202, 500]
            """);
        var result = Extract("services.AddControllers();", config: config);

        Assert.Equal(["200:Order", "500:ErrorInfo"], Arms(result, "Get"));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW5002");
        Assert.Equal("responses.global[0].statuses", warning.Subject);
        Assert.Contains("202", warning.Message);
    }

    [Fact]
    public void A_Well_Known_Type_Can_Be_Declared_By_Its_Full_Name()
    {
        var result = Extract("services.AddControllers();", config: Config("""
            responses:
              global:
                - type: Microsoft.AspNetCore.Mvc.ProblemDetails
                  statuses: [500]
            """));

        Assert.Equal(["200:Order", "500:ProblemDetails"], Arms(result, "Get"));
        Assert.Contains(result.Model.Types, t => t.Name == "ProblemDetails");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW5004" or "SW4002");
    }

    [Fact]
    public void A_Framework_Call_In_The_Options_Lambda_Does_Not_Pull_In_A_Source_Method_Of_That_Name()
    {
        // #186: options.Filters.Add(…) binds to the framework's FilterCollection.Add. A method
        // of the backend that is also called Add, and adds a response type to some other
        // collection, is no helper of the lambda.
        var result = Extract(
            "services.AddControllers(options => options.Filters.Add(new Microsoft.AspNetCore.Mvc.RequireHttpsAttribute()));",
            helpers: """
                private static readonly FilterCollection Unused = new();
                public static void Add() => Unused.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500));
                """);

        Assert.Equal(["200:Order"], Arms(result, "Get"));
    }

    [Theory]
    // #194, review: a helper of a referenced project has its syntax in another compilation,
    // which has to be asked for its semantic model. Asking the backend's own failed the run.
    [InlineData("services.AddControllers(options => Shared.Errors.Add(options));")]
    [InlineData("services.AddControllers(options => Shared.Errors.AddTo(options.Filters));")]
    public void A_Global_Filter_Added_By_A_Helper_Of_A_Referenced_Project_Is_Read(string registration)
    {
        var result = Extract(registration, library: """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.Filters;

            namespace Shared;

            public static class Errors
            {
                public static void Add(MvcOptions options) => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 500));
                public static void AddTo(FilterCollection filters) => filters.Add(new ProducesResponseTypeAttribute(typeof(void), 500));
            }
            """);

        Assert.Equal(["200:Order", "500"], Arms(result, "Get"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }
}
