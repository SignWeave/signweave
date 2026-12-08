using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #214, ADR 0035: an operation of a controller with <c>[ApiController]</c> that reads something
/// model binding can refuse has a derived 400 arm with a <c>ValidationProblemDetails</c>, unless
/// the backend turns that response off or replaces it. What the framework answers is pinned by
/// <c>ModelValidationResponseTests</c> in the .NET generator's tests.
/// </summary>
public sealed class ValidationArmTests
{
    /// <summary>A referenced project with helpers the backend's options lambdas call.</summary>
    private const string Library = """
        using Microsoft.AspNetCore.Mvc;

        namespace Shared;

        public static class Defaults
        {
            public static void Quiet(ApiBehaviorOptions options) => options.SuppressModelStateInvalidFilter = true;
            public static void Replace(ApiBehaviorOptions options) => options.InvalidModelStateResponseFactory = context => Make(context);
            public static IActionResult Make(ActionContext context) => new UnprocessableEntityResult();
        }
        """;

    private static ExtractionResult Extract(string actions, string setup = "", string? yaml = null, string controllerAttributes = "ApiController, ", bool withLibrary = false, string types = "", string target = "typescript")
    {
        var compilation = Compile(withLibrary, $$"""
            using System;
            using System.Collections.Generic;
            using System.ComponentModel.DataAnnotations;
            using System.Threading;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Options;

            namespace Test;

            public sealed record ErrorInfo(string Code);
            public sealed record Item(int Id);
            public enum Kind { One, Two }
            public sealed class Filter { public int Page { get; set; } }

            // Read from one text, and validates itself.
            public sealed class Checked : IValidatableObject
            {
                public static bool TryParse(string? text, out Checked value) { value = new Checked(); return true; }
                public IEnumerable<ValidationResult> Validate(ValidationContext context) => [];
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services, bool flag)
                {
                    {{setup}}
                }

                internal static void Quiet(ApiBehaviorOptions options) => options.SuppressModelStateInvalidFilter = true;
                private static Action<ApiBehaviorOptions> Create() => throw null!;
                private static void Replace(ApiBehaviorOptions options) => options.InvalidModelStateResponseFactory = _ => new OkResult();
            }

            {{types}}

            [{{controllerAttributes}}Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compile(bool withLibrary, string source)
        => withLibrary ? CompilationFixture.BuildWithProjectReference(Library, source) : CompilationFixture.Build(source);

    /// <summary>The arms of the one operation, e.g. <c>200:Item</c>, <c>400:ValidationProblemDetails</c>, <c>404</c>, <c>400:A|B?</c>.</summary>
    private static string[] Arms(ExtractionResult result)
        => Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses
            .Select(r => r.BodyTypes.Count == 0
                ? $"{r.StatusCode}"
                : $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(Name))}{(r.IsBodyOptional ? "?" : "")}")
            .ToArray();

    private static string Name(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..],
        ArrayTypeRef array => Name(array.Element) + "[]",
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.ToString()!,
    };

    private const string Validation = "400:ValidationProblemDetails";

    private const string All = "responses:\n  invalidModelState: all";

    // ── The default, `validation`: what is validated ──

    [Theory]
    // A body, inferred or with [FromBody], also an optional one.
    [InlineData("[HttpPost] public Item Run(Item item) => item;")]
    [InlineData("[HttpPost] public Item Run([FromBody] Item item) => item;")]
    [InlineData("[HttpPost] public Item Run(Item? item = null) => item!;")]
    // A query object, a form.
    [InlineData("[HttpGet] public Item Run([FromQuery] Filter filter) => default!;")]
    [InlineData("[HttpPost] public Item Run(IFormFile file) => default!;")]
    // A text from the query or a header that may not be null and has no default.
    [InlineData("[HttpGet] public Item Run(string q) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromHeader] string token) => default!;")]
    // A validation attribute or [BindRequired], whatever the parameter is and wherever it is read.
    [InlineData("[HttpGet] public Item Run([StringLength(2)] string? q) => default!;")]
    [InlineData("[HttpGet] public Item Run([Range(1, 5)] int n) => default!;")]
    [InlineData("[HttpGet(\"{id:int}\")] public Item Run([Range(1, 5)] int id) => default!;")]
    [InlineData("[HttpGet(\"{name}\")] public Item Run([MaxLength(2)] string name) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery, MinLength(1)] string[] tags) => default!;")]
    [InlineData("[HttpGet] public Item Run([BindRequired] string? q) => default!;")]
    [InlineData("[HttpGet] public Item Run([BindRequired] int n) => default!;")]
    // A type that validates itself.
    [InlineData("[HttpGet] public Item Run(Checked value) => default!;")]
    public void By_Default_An_Operation_Whose_Request_Is_Validated_Has_The_Validation_Arm(string action)
    {
        Assert.Equal(["200:Item", Validation], Arms(Extract(action)));
    }

    [Theory]
    // Values that are only converted from text: a wrong one is a bug of the caller.
    [InlineData("[HttpGet] public Item Run(int n) => default!;")]
    [InlineData("[HttpGet] public Item Run(int? n) => default!;")]
    [InlineData("[HttpGet] public Item Run(bool on) => default!;")]
    [InlineData("[HttpGet] public Item Run(Kind kind) => default!;")]
    [InlineData("[HttpGet] public Item Run(DateTime at) => default!;")]
    [InlineData("[HttpGet(\"{id}\")] public Item Run(int id) => default!;")]
    [InlineData("[HttpGet(\"{id}\")] public Item Run(Guid id) => default!;")]
    [InlineData("[HttpGet(\"{id:int}\")] public Item Run(byte id) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] int[] ids) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromHeader] int version) => default!;")]
    // A text of the route.
    [InlineData("[HttpGet(\"{name}\")] public Item Run(string name) => default!;")]
    [InlineData("[HttpGet(\"{**path}\")] public Item Run(string path) => default!;")]
    // Nothing that could be refused at all.
    [InlineData("[HttpGet] public Item Run() => default!;")]
    [InlineData("[HttpGet] public Item Run(CancellationToken token) => default!;")]
    [InlineData("[HttpGet] public Item Run(string? q) => default!;")]
    [InlineData("[HttpGet] public Item Run(string q = \"x\") => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] string[] tags) => default!;")]
    public void By_Default_An_Operation_That_Only_Converts_Values_Has_No_Validation_Arm(string action)
    {
        Assert.Equal(["200:Item"], Arms(Extract(action)));
    }

    // ── `all`: everything the framework can answer with its 400 ──

    [Theory]
    // A value that is converted from text.
    [InlineData("[HttpGet] public Item Run(int n) => default!;")]
    [InlineData("[HttpGet] public Item Run(int? n) => default!;")]
    [InlineData("[HttpGet] public Item Run(bool on) => default!;")]
    [InlineData("[HttpGet] public Item Run(Kind kind) => default!;")]
    [InlineData("[HttpGet] public Item Run(DateTime at) => default!;")]
    [InlineData("[HttpGet(\"{id}\")] public Item Run(int id) => default!;")]
    [InlineData("[HttpGet(\"{id}\")] public Item Run(Guid id) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] int[] ids) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromHeader] int version) => default!;")]
    // A constraint that lets through more than the type holds, or reads from elsewhere.
    [InlineData("[HttpGet(\"{id:int}\")] public Item Run(byte id) => default!;")]
    [InlineData("[HttpGet(\"{id:min(1)}\")] public Item Run(int id) => default!;")]
    [InlineData("[HttpGet(\"{id:int}\")] public Item Run([FromQuery] int id) => default!;")]
    // A text of the route that may not be null: a blank one is refused.
    [InlineData("[HttpGet(\"{name}\")] public Item Run(string name) => default!;")]
    // And what `validation` has.
    [InlineData("[HttpPost] public Item Run(Item item) => item;")]
    [InlineData("[HttpGet] public Item Run(string q) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] Filter filter) => default!;")]
    [InlineData("[HttpGet] public Item Run([StringLength(2)] string? q) => default!;")]
    public void With_All_Every_Operation_Whose_Request_Can_Be_Refused_Has_The_Validation_Arm(string action)
    {
        Assert.Equal(["200:Item", Validation], Arms(Extract(action, yaml: All)));
    }

    [Theory]
    [InlineData("[HttpGet] public Item Run() => default!;")]
    [InlineData("[HttpGet] public Item Run(CancellationToken token) => default!;")]
    [InlineData("[HttpGet] public Item Run(string? q) => default!;")]
    [InlineData("[HttpGet] public Item Run(string q = \"x\") => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] string[] tags) => default!;")]
    [InlineData("[HttpGet] public Item Run([FromQuery] List<string> tags) => default!;")]
    // A route constraint refuses the value first, and that is a 404.
    [InlineData("[HttpGet(\"{id:int}\")] public Item Run(int id) => default!;")]
    [InlineData("[HttpGet(\"{id:long}\")] public Item Run(long? id) => default!;")]
    [InlineData("[HttpGet(\"{id:guid}\")] public Item Run(Guid id) => default!;")]
    [InlineData("[HttpGet(\"{id:int:min(1)}\")] public Item Run(int id) => default!;")]
    public void With_All_An_Operation_With_Nothing_To_Refuse_Has_No_Validation_Arm(string action)
    {
        Assert.Equal(["200:Item"], Arms(Extract(action, yaml: All)));
    }

    [Fact]
    public void With_None_No_Operation_Has_The_Arm()
    {
        Assert.Equal(["200:Item"], Arms(Extract("[HttpPost] public Item Run(Item item) => item;", yaml: "responses:\n  invalidModelState: none")));
    }

    [Fact]
    public void Without_ApiController_There_Is_No_Validation_Arm()
    {
        Assert.Equal(["200:Item"], Arms(Extract("[HttpPost] public Item Run([FromBody] Item item) => item;", controllerAttributes: "")));
    }

    [Fact]
    public void ValidationProblemDetails_Is_A_Type_Of_The_Model()
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;");

        Assert.Contains(result.Model.Types, t => t.Name == "ValidationProblemDetails");
        Assert.Contains(result.Model.Types, t => t.Name == "HttpValidationProblemDetails");
        Assert.Contains(result.Model.Types, t => t.Name == "ProblemDetails");
    }

    // ── What the action declares itself ──

    [Theory]
    // A validation problem, or the framework's problem of an annotation without a type,
    // describes the framework's response as well: it wins.
    [InlineData("[HttpPost] public Results<Ok<Item>, ValidationProblem> Run(Item item) => default!;", "400:HttpValidationProblemDetails")]
    [InlineData("[HttpPost] public Results<Ok<Item>, BadRequest<ValidationProblemDetails>> Run(Item item) => default!;", "400:ValidationProblemDetails")]
    [InlineData("[HttpPost, ProducesResponseType(400)] public ActionResult<Item> Run(Item item) => default!;", "400:ProblemDetails")]
    // A plain ProblemDetails the action declares is the other answer (#358): both, untold (SW2038, not SW2004).
    [InlineData("[HttpPost] public Results<Ok<Item>, BadRequest<ProblemDetails>> Run(Item item) => default!;", "400:ProblemDetails|ValidationProblemDetails")]
    // No body: the status is shared with the framework's response.
    [InlineData("[HttpPost] public Results<Ok<Item>, BadRequest> Run(Item item) => default!;", "400:ValidationProblemDetails?")]
    // Another body: the server answers 400 with either, so the arm has both.
    [InlineData("[HttpPost] public Results<Ok<Item>, BadRequest<ErrorInfo>> Run(Item item) => default!;", "400:ErrorInfo|ValidationProblemDetails")]
    [InlineData("[HttpPost] public Results<Ok<Item>, BadRequest<string>> Run(Item item) => default!;", "400:String|ValidationProblemDetails")]
    [InlineData("[HttpPost, ProducesResponseType<ErrorInfo>(400)] public ActionResult<Item> Run(Item item) => default!;", "400:ErrorInfo|ValidationProblemDetails")]
    [InlineData("[HttpPost, ProducesResponseType(typeof(ErrorInfo), 400)] public ActionResult<Item> Run(Item item) => default!;", "400:ErrorInfo|ValidationProblemDetails")]
    public void An_Arm_The_Action_Declares_For_400_Is_Kept_And_Shares_The_Status(string action, string arm)
    {
        var result = Extract(action);

        Assert.Equal(["200:Item", arm], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Theory]
    // Nothing of the request is validated: the action's own 400 is all there is.
    [InlineData("[HttpGet] public Results<Ok<Item>, BadRequest<ErrorInfo>> Run() => default!;")]
    [InlineData("[HttpGet(\"{id}\")] public Results<Ok<Item>, BadRequest<ErrorInfo>> Run(int id) => default!;")]
    public void An_Own_400_Of_An_Operation_Without_The_Derived_Arm_Stays_As_Declared(string action)
    {
        Assert.Equal(["200:Item", "400:ErrorInfo"], Arms(Extract(action)));
    }

    [Fact]
    public void The_Arm_Stands_Next_To_The_Arms_Authorization_Derives()
    {
        Assert.Equal(
            ["200:Item", Validation, "401", "403"],
            Arms(Extract("[HttpPost, Authorize(Roles = \"admin\")] public Item Run(Item item) => item;")));
    }

    // ── A global arm for 400 (ADR 0032) ──

    private const string Global400 = "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));";

    [Fact]
    public void A_Global_400_Is_Merged_With_The_Validation_Arm_Without_A_Warning()
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", Global400);

        Assert.Equal(["200:Item", "400:ErrorInfo|ValidationProblemDetails"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void A_Global_400_Alone_Types_An_Operation_With_Nothing_To_Refuse()
    {
        Assert.Equal(["200:Item", "400:ErrorInfo"], Arms(Extract("[HttpGet] public Item Run() => default!;", Global400)));
    }

    [Fact]
    public void A_Global_400_From_The_Config_Is_Merged_The_Same_Way()
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", yaml: """
            responses:
              global:
                - type: Test.ErrorInfo
                  statuses: [400]
            """);

        Assert.Equal(["200:Item", "400:ErrorInfo|ValidationProblemDetails"], Arms(result));
    }

    [Fact]
    public void A_Global_400_Without_A_Body_Leaves_The_Validation_Body_Optional()
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 400)));");

        Assert.Equal(["200:Item", "400:ValidationProblemDetails?"], Arms(result));
    }

    [Fact]
    public void An_Arm_Of_The_Action_Joins_The_Global_One_And_Shares_The_Status_With_The_Validation_Arm()
    {
        var result = Extract("[HttpPost] public Results<Ok<Item>, BadRequest<Item>> Run(Item item) => default!;", Global400);

        // Three bodies for one status (#261), which a client tells apart by a member each of the
        // closed ones always writes and the validation problem's errors (#269): no SW2004.
        Assert.Equal(["200:Item", "400:Item|ErrorInfo|ValidationProblemDetails"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    // ── The backend turns the response off, or replaces it ──

    [Theory]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(o => o.SuppressModelStateInvalidFilter = true);")]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(o => { o.SuppressModelStateInvalidFilter = true; });")]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    [InlineData("services.PostConfigure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    // In a helper the lambda calls.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => Quiet(o));")]
    // Next to a factory: nothing is answered, whatever it would write.
    [InlineData("services.Configure<ApiBehaviorOptions>(o => { o.InvalidModelStateResponseFactory = _ => new OkResult(); o.SuppressModelStateInvalidFilter = true; });")]
    public void SuppressModelStateInvalidFilter_Leaves_No_Validation_Arm_And_No_Warning(string setup)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup);

        Assert.Equal(["200:Item"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Fact]
    public void A_Switch_That_Stays_Off_Changes_Nothing()
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            "services.Configure<ApiBehaviorOptions>(o => { o.SuppressModelStateInvalidFilter = false; o.SuppressMapClientErrors = true; });");

        Assert.Equal(["200:Item", Validation], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = context => new UnprocessableEntityObjectResult(context.ModelState));", "InvalidModelStateResponseFactory")]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = flag);", "SuppressModelStateInvalidFilter")]
    public void A_Response_That_Is_Replaced_Or_Cannot_Be_Read_Derives_Nothing_And_Names_The_Config_Key(string setup, string names)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup);

        Assert.Equal(["200:Item"], Arms(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("responses.invalidModelState", warning.Subject);
        Assert.Contains(names, warning.Message);
        Assert.Contains("responses.invalidModelState in signweave.yaml", warning.Message);
    }

    [Fact]
    public void A_Replaced_Response_Leaves_A_Global_400_Unmerged()
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            Global400 + " services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(new ErrorInfo(\"invalid\")));",
            yaml: "responses:\n  invalidModelState: none");

        Assert.Equal(["200:Item", "400:ErrorInfo"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    [InlineData("validation", "services.Configure<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);", true)]
    [InlineData("validation", "services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = _ => new OkResult());", true)]
    [InlineData("all", "services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = _ => new OkResult());", true)]
    [InlineData("none", "", false)]
    [InlineData("none", "services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = _ => new OkResult());", false)]
    public void The_Config_Key_Replaces_The_Detection_And_Ends_The_Warning(string value, string setup, bool hasArm)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup, yaml: $"responses:\n  invalidModelState: {value}");

        Assert.Equal(hasArm ? ["200:Item", Validation] : ["200:Item"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    // ── A helper in a referenced project: its syntax belongs to another compilation ──

    [Theory]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => Shared.Defaults.Quiet(o));")]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(o => Shared.Defaults.Quiet(o));")]
    public void A_Helper_In_A_Referenced_Project_Is_Read_With_That_Projects_Model(string setup)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup, withLibrary: true);

        Assert.Equal(["200:Item"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => Shared.Defaults.Replace(o));")]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = context => Shared.Defaults.Make(context));")]
    public void A_Factory_From_A_Referenced_Project_Is_Reported_Like_Any_Other(string setup)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup, withLibrary: true);

        Assert.Equal(["200:Item"], Arms(result));
        Assert.Equal("responses.invalidModelState", Assert.Single(result.Diagnostics, d => d.Code == "SW2009").Subject);
    }

    // ── Every way to configure ApiBehaviorOptions (point 4 of the review of #214) ──

    [Theory]
    // A method group in place of the lambda.
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(Quiet);")]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(Startup.Quiet);")]
    [InlineData("services.Configure<ApiBehaviorOptions>(Quiet);")]
    [InlineData("services.PostConfigure<ApiBehaviorOptions>(Quiet);")]
    // The options builder.
    [InlineData("services.AddOptions<ApiBehaviorOptions>().Configure(o => o.SuppressModelStateInvalidFilter = true);")]
    [InlineData("services.AddOptions<ApiBehaviorOptions>().PostConfigure(o => o.SuppressModelStateInvalidFilter = true);")]
    [InlineData("services.AddOptions<ApiBehaviorOptions>().Configure(Quiet);")]
    [InlineData("services.AddOptions<ApiBehaviorOptions>().Configure<IServiceProvider>((o, provider) => o.SuppressModelStateInvalidFilter = true);")]
    // For every name.
    [InlineData("services.ConfigureAll<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    [InlineData("services.PostConfigureAll<ApiBehaviorOptions>(o => o.SuppressModelStateInvalidFilter = true);")]
    public void The_Switch_Is_Read_Wherever_The_Options_Are_Configured(string setup)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup);

        Assert.Equal(["200:Item"], Arms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    [InlineData("services.AddControllers().ConfigureApiBehaviorOptions(Replace);")]
    [InlineData("services.AddOptions<ApiBehaviorOptions>().Configure(o => o.InvalidModelStateResponseFactory = _ => new OkResult());")]
    public void A_Factory_Is_Reported_Wherever_The_Options_Are_Configured(string setup)
    {
        var result = Extract("[HttpPost] public Item Run(Item item) => item;", setup);

        Assert.Equal(["200:Item"], Arms(result));
        Assert.Equal("responses.invalidModelState", Assert.Single(result.Diagnostics, d => d.Code == "SW2009").Subject);
    }

    [Theory]
    [InlineData("public void Configure(ApiBehaviorOptions options) => options.SuppressModelStateInvalidFilter = true;", "IConfigureOptions<ApiBehaviorOptions>", false)]
    [InlineData("void IConfigureOptions<ApiBehaviorOptions>.Configure(ApiBehaviorOptions options) { options.SuppressModelStateInvalidFilter = true; }", "IConfigureOptions<ApiBehaviorOptions>", false)]
    [InlineData("public void PostConfigure(string? name, ApiBehaviorOptions options) => options.SuppressModelStateInvalidFilter = true;", "IPostConfigureOptions<ApiBehaviorOptions>", false)]
    [InlineData("public void Configure(ApiBehaviorOptions options) => options.InvalidModelStateResponseFactory = _ => new OkResult();", "IConfigureOptions<ApiBehaviorOptions>", true)]
    public void An_Options_Class_Of_The_Backend_Is_Read(string member, string implements, bool warns)
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            types: $$"""public sealed class ApiSetup : {{implements}} { {{member}} }""");

        Assert.Equal(["200:Item"], Arms(result));
        Assert.Equal(warns ? 1 : 0, result.Diagnostics.Count(d => d.Code == "SW2009"));
    }

    [Fact]
    public void An_Options_Class_For_Other_Options_Is_None_Of_This()
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            types: "public sealed class MvcSetup : IConfigureOptions<MvcOptions> { public void Configure(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = true; }");

        Assert.Equal(["200:Item", Validation], Arms(result));
    }

    [Theory]
    // A delegate that comes from elsewhere, and options handed to a method without source.
    [InlineData("Action<ApiBehaviorOptions> configure = Create(); services.Configure(configure);")]
    [InlineData("services.Configure<ApiBehaviorOptions>(o => GC.KeepAlive(o));")]
    public void Options_Configured_By_Code_That_Cannot_Be_Read_Are_Reported(string setup)
    {
        var result = Extract(
            "[HttpPost] public Item Run(Item item) => item;",
            setup);

        Assert.Equal(["200:Item"], Arms(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("responses.invalidModelState", warning.Subject);
        Assert.Contains("could not be read", warning.Message);
    }

    // ── The names the arm reserves ──

    [Theory]
    // The TypeScript family emits the body as one interface with the members of its bases, so
    // only its own name is taken there.
    [InlineData("ProblemDetails")]
    [InlineData("HttpValidationProblemDetails")]
    public void In_TypeScript_A_Backend_Type_Named_Like_A_Base_Of_The_Body_Still_Generates(string name)
    {
        var result = Extract($"[HttpPost] public Test.{name} Run(Item item) => default!;", types: $"public sealed record {name}(string Code);");

        Assert.Equal([$"200:{name}", Validation], Arms(result));
        Assert.Contains(result.Model.Types, t => t.Id.Value == $"Test.{name}");
    }

    [Theory]
    [InlineData("typescript", "ValidationProblemDetails")]
    // The .NET client emits the base records too, so there all three names are taken.
    [InlineData("dotnet", "ValidationProblemDetails")]
    [InlineData("dotnet", "HttpValidationProblemDetails")]
    [InlineData("dotnet", "ProblemDetails")]
    public void A_Backend_Type_With_A_Name_The_Body_Takes_Collides(string target, string name)
    {
        var error = Assert.Throws<ExtractionException>(() => Extract(
            $"[HttpPost] public Test.{name} Run(Item item) => default!;",
            types: $"public sealed record {name}(string Code);",
            target: target));

        Assert.Contains($"'Test.{name}'", error.Message);
        Assert.Contains("[ClientRename", error.Message);
    }
}
