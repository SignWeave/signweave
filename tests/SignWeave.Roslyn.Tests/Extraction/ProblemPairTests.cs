using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #358: the framework's plain <c>ProblemDetails</c> and a validation problem in one arm. Nothing
/// on the wire tells them apart, so the arm has both, untold, wherever the pair meets, and
/// <c>SW2038</c> names the operations once for the run; <c>responses.problemDiscriminator</c>
/// declares a member the backend writes into both, by whose values the arm is split.
/// </summary>
public sealed class ProblemPairTests
{
    private const string GlobalProblem = "responses:\n  global:\n    - type: Microsoft.AspNetCore.Mvc.ProblemDetails\n      statuses: [400]\n";

    private const string Discriminator = "  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: [validation, httpValidation]\n";

    private const string Create = "[HttpPost] public Created<Signal> Create(SignalDraft draft) => default!;";

    private static ExtractionResult Extract(string actions, string setup = "", string controllerAttributes = "", string? yaml = null)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ApiExplorer;
            using Microsoft.Extensions.DependencyInjection;

            namespace Kiosk;

            public sealed record Signal(int Id, string Name);
            public sealed record SignalDraft(string Name);
            public sealed record Denial(string Reason);
            public sealed record Fault(string? Title, string? Detail);

            public static class SignalConventions
            {
                [ProducesResponseType(typeof(ProblemDetails), 400)]
                [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
                public static void Create([ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)] object model) { }
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    {{setup}}
                }
            }

            [{{controllerAttributes}}ApiController, Route("signals")]
            public sealed class SignalsController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    /// <summary>The 400 arm of an operation, or that of another status, e.g. <c>ProblemDetails|ValidationProblemDetails?</c>, with its forms where it has them.</summary>
    private static string Arm(ExtractionResult result, string operation = "Create", int status = 400)
    {
        var arm = result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.Single(r => r.StatusCode == status);
        return string.Join("|", arm.BodyTypes.Select(Name)) + (arm.IsBodyOptional ? "?" : "")
            + (arm.Forms is null ? "" : " by " + string.Join(", ", arm.Forms.Select(f => Name(f.Type) + ":" + f.Test switch
            {
                MemberValuesTest values => $"{values.Member}={string.Join("/", values.Strings)}",
                null => "default",
                var test => test.GetType().Name,
            })));
    }

    private static string Name(TypeRef type) => type is NamedTypeRef named ? named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..] : type.ToString()!;

    private static string Codes(ExtractionResult result)
        => string.Join(",", result.Diagnostics.Where(d => d.Code is "SW2004" or "SW2038").Select(d => d.Code).Distinct().Order());

    public static TheoryData<string, string, string, string?, string, string> Sources => new()
    {
        // ── Where the pair meets: both, untold, SW2038 instead of SW2004 ──
        // A declared ProblemDetails next to model validation (it collapsed into ProblemDetails before).
        { "responses.global", Create, "", GlobalProblem, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "responses.global, AddProblemDetails, pages", Create, "services.AddProblemDetails(); app.UseStatusCodePages();", GlobalProblem, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "global filter", Create, "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute<ProblemDetails>(400)));", null, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "annotation", "[HttpPost, ProducesResponseType<ProblemDetails>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", "", null, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "ProblemHttpResult, annotation", "[HttpPost, ProducesResponseType<ProblemDetails>(400, \"application/problem+json\")] public Results<Created<Signal>, ProblemHttpResult> Create(SignalDraft draft) => default!;", "", null, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "result type", "[HttpPost] public Results<Created<Signal>, BadRequest<ProblemDetails>> Create(SignalDraft draft) => default!;", "", null, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "BadRequest() of an IActionResult, global", "[HttpPost] public IActionResult Create(SignalDraft draft) => BadRequest();", "", GlobalProblem, "ProblemDetails|ValidationProblemDetails", "SW2038" },
        { "empty BadRequest under pages, global", "[HttpPost] public Results<Created<Signal>, BadRequest> Create(SignalDraft draft) => default!;", "", GlobalProblem + "  emptyErrorBody: problemDetails\n", "ProblemDetails|ValidationProblemDetails?", "SW2038" },
        // A validation problem declared next to a global ProblemDetails (SW2004 before).
        { "Upload", "[HttpPost, ProducesResponseType<HttpValidationProblemDetails>(400, \"application/problem+json\")] public Results<Created<Signal>, ProblemHttpResult> Upload(IFormFile file) => default!;", "services.AddProblemDetails(); app.UseStatusCodePages();", GlobalProblem, "HttpValidationProblemDetails|ProblemDetails", "SW2038" },
        { "annotation of the validation problem, global", "[HttpGet, ProducesResponseType<ValidationProblemDetails>(400)] public ActionResult<Signal> Create() => default!;", "", GlobalProblem, "ValidationProblemDetails|ProblemDetails", "SW2038" },
        // Both in the return type, and the pages' problem next to the typed ValidationProblem (#334).
        { "Results of both", "[HttpGet] public Results<Ok<Signal>, BadRequest<ProblemDetails>, ValidationProblem> Create() => default!;", "", null, "ProblemDetails|HttpValidationProblemDetails", "SW2038" },
        { "pages next to ValidationProblem", "[HttpGet] public Results<Ok<Signal>, BadRequest, ValidationProblem> Create() => default!;", "", "responses:\n  emptyErrorBody: problemDetails\n", "ProblemDetails|HttpValidationProblemDetails?", "SW2038" },

        // ── Unchanged ──
        // A status declared without a type: the framework's problem stands for both.
        { "annotation without a type", "[HttpPost, ProducesResponseType(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", "", null, "ProblemDetails", "" },
        { "global filter without a type", Create, "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(400)));", null, "ProblemDetails", "" },
        { "MVC's BadRequestResult", "[HttpPost] public BadRequestResult Create(SignalDraft draft) => default!;", "", null, "ProblemDetails?", "" },
        // One of the two only.
        { "global without validation", "[HttpGet] public Signal Create() => default!;", "", GlobalProblem, "ProblemDetails", "" },
        { "global validation problem", Create, "", "responses:\n  global:\n    - type: Microsoft.AspNetCore.Mvc.ValidationProblemDetails\n      statuses: [400]\n", "ValidationProblemDetails", "" },
        { "Upload without a global", "[HttpPost, ProducesResponseType<HttpValidationProblemDetails>(400, \"application/problem+json\")] public Results<Created<Signal>, ProblemHttpResult> Upload(IFormFile file) => default!;", "services.AddProblemDetails(); app.UseStatusCodePages();", null, "HttpValidationProblemDetails", "" },
        // The rules of #345 and #343 make the arm one type: they win.
        { "#345", "[HttpPost] public Results<Created<Signal>, BadRequest> Create(SignalDraft draft) => default!;", "", "responses:\n  emptyErrorBody: problemDetails\n", "ValidationProblemDetails?", "" },
        { "#343", "[HttpGet] public Results<Ok<Signal>, BadRequest, ValidationProblem> Create() => default!;", "services.AddProblemDetails(); app.UseStatusCodePages();", null, "HttpValidationProblemDetails?", "" },
        // A body of the backend's own next to the pair: the evidence of ADR 0038, as before.
        { "a body of its own as well", "[HttpPost, ProducesResponseType<Denial>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", "", GlobalProblem, "Denial|ProblemDetails|ValidationProblemDetails", "SW2004" },
        // The same as two annotations, the ProblemDetails first: the validation problem joins
        // in either order (it did not with the ProblemDetails first before).
        { "two annotations, a body of its own", "[HttpPost, ProducesResponseType<ProblemDetails>(400), ProducesResponseType<Denial>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", "", null, "ProblemDetails|ValidationProblemDetails|Denial", "SW2004" },
        { "two annotations, a body of its own first", "[HttpPost, ProducesResponseType<Denial>(400), ProducesResponseType<ProblemDetails>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", "", null, "Denial|ValidationProblemDetails|ProblemDetails", "SW2004" },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public void Where_The_Pair_Meets_The_Arm_Has_Both_Untold(string source, string action, string setup, string? yaml, string arm, string codes)
    {
        var result = Extract(action.Replace("Upload(", "Create(", StringComparison.Ordinal), setup, yaml: yaml);

        Assert.True(arm == Arm(result), $"{source}: {Arm(result)}");
        Assert.True(codes == Codes(result), $"{source}: {Codes(result)}");
    }

    /// <summary>
    /// The framework's problem for a status without a type, declared twice: by a global filter
    /// and on the action. The two are one body, of which the same is known as of one: that
    /// nothing tells it from the validation problem, and its content type.
    /// </summary>
    [Theory]
    [InlineData(400, "", "ProducesResponseType(400)")]
    [InlineData(404, "ProducesResponseType<Fault>(404)", "ProducesResponseType<Fault>(404), ProducesResponseType(404)")]
    public void A_Status_Declared_Twice_Without_A_Type_Is_The_Same_As_Once(int status, string once, string twice)
    {
        ExtractionResult WithGlobalFilter(string attributes) => Extract(
            $"[HttpPost{(attributes.Length == 0 ? "" : ", " + attributes)}] public ActionResult<Signal> Create(SignalDraft draft) => default!;",
            $"services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute({status})));");
        var single = WithGlobalFilter(once);
        var doubled = WithGlobalFilter(twice);

        Assert.Equal(Arm(single, status: status), Arm(doubled, status: status));
        Assert.Equal("", Codes(single));
        Assert.Equal("", Codes(doubled));
    }

    [Fact]
    public void A_Convention_That_Names_ProblemDetails_Gives_The_Pair_And_One_Without_A_Type_Does_Not()
    {
        var own = Extract("[HttpPost] public ActionResult<Signal> Create(SignalDraft draft) => default!;", controllerAttributes: "ApiConventionType(typeof(SignalConventions)), ");
        var framework = Extract("[HttpPost] public ActionResult<Signal> Create(SignalDraft draft) => default!;", controllerAttributes: "ApiConventionType(typeof(DefaultApiConventions)), ");

        Assert.Equal("ProblemDetails|ValidationProblemDetails", Arm(own));
        Assert.Equal("ValidationProblemDetails", Arm(framework));
        Assert.DoesNotContain(framework.Diagnostics, d => d.Code == "SW2038");
    }

    [Fact]
    public void A_Controller_Annotation_Gives_The_Pair()
    {
        var result = Extract("[HttpPost] public ActionResult<Signal> Create(SignalDraft draft) => default!;", controllerAttributes: "ProducesResponseType<ProblemDetails>(400), ");

        Assert.Equal("ProblemDetails|ValidationProblemDetails", Arm(result));
    }

    [Fact]
    public void The_Warning_Is_One_For_The_Run_Under_The_Key_And_Names_The_Operations()
    {
        var actions = string.Join("\n", Enumerable.Range(1, 7).Select(i => $"[HttpPost(\"{i}\")] public Created<Signal> Create{i}(SignalDraft draft) => default!;"))
            + "\n[HttpGet] public Signal Get() => default!;";
        var result = Extract(actions, yaml: GlobalProblem);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2038");
        Assert.Equal("responses.problemDiscriminator", warning.Subject);
        Assert.StartsWith("7 operations answer a status with the framework's plain ProblemDetails or a validation problem", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Signals.Create1 (400), Signals.Create2 (400), Signals.Create3 (400), Signals.Create4 (400), Signals.Create5 (400) and 2 more.", warning.Message, StringComparison.Ordinal);
        Assert.Contains("responses.problemDiscriminator", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Signals.Get", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Theory]
    // Two annotations for 400 are arms of their own until the merge: their order changes nothing.
    [InlineData("HttpValidationProblemDetails", "ProblemDetails|HttpValidationProblemDetails")]
    [InlineData("ValidationProblemDetails", "ProblemDetails|ValidationProblemDetails")]
    public void Two_Annotations_Give_The_Same_Pair_In_Either_Order(string validation, string pair)
    {
        string Action(string first, string second)
            => $"[HttpPost, ProducesResponseType(typeof({first}), 400), ProducesResponseType(typeof({second}), 400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;";
        var problemFirst = Extract(Action("ProblemDetails", validation));
        var validationFirst = Extract(Action(validation, "ProblemDetails"));
        var told = Extract(Action("ProblemDetails", validation), yaml: "responses:\n" + Discriminator);
        var toldReversed = Extract(Action(validation, "ProblemDetails"), yaml: "responses:\n" + Discriminator);

        // The validation side is the declared one; no ValidationProblemDetails joins it.
        foreach (var result in (ExtractionResult[])[problemFirst, validationFirst])
        {
            Assert.Equal(pair.Split('|').Order(StringComparer.Ordinal), Arm(result).Split('|').Order(StringComparer.Ordinal));
            Assert.Equal("SW2038", Codes(result));
        }
        foreach (var result in (ExtractionResult[])[told, toldReversed])
        {
            Assert.Contains($" by {validation}:$type=validation/httpValidation, ProblemDetails:$type=problem", Arm(result), StringComparison.Ordinal);
            Assert.Equal("", Codes(result));
        }
    }

    [Fact]
    public void A_Backend_Without_The_Pair_Has_No_Warning()
    {
        var result = Extract(Create + "\n[HttpGet(\"{id}\")] public Results<Ok<Signal>, NotFound<Denial>> Get(int id) => default!;");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2038");
    }

    // ── responses.problemDiscriminator ──

    [Theory]
    [InlineData(Create, "", "ProblemDetails|ValidationProblemDetails by ValidationProblemDetails:$type=validation/httpValidation, ProblemDetails:$type=problem")]
    [InlineData("[HttpPost, ProducesResponseType<HttpValidationProblemDetails>(400, \"application/problem+json\")] public Results<Created<Signal>, ProblemHttpResult> Create(IFormFile file) => default!;", "services.AddProblemDetails(); app.UseStatusCodePages();",
        "HttpValidationProblemDetails|ProblemDetails by HttpValidationProblemDetails:$type=validation/httpValidation, ProblemDetails:$type=problem")]
    public void A_Declared_Discriminator_Splits_The_Arm_By_Its_Values(string action, string setup, string arm)
    {
        var result = Extract(action, setup, yaml: GlobalProblem + Discriminator);

        Assert.Equal(arm, Arm(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2038" or "SW2004");
    }

    [Fact]
    public void The_Discriminator_Splits_The_Pairs_Of_Status_Code_Pages_As_Well()
    {
        var result = Extract("[HttpGet] public Results<Ok<Signal>, BadRequest, ValidationProblem> Create() => default!;", yaml: "responses:\n  emptyErrorBody: problemDetails\n" + Discriminator);

        Assert.Equal("ProblemDetails|HttpValidationProblemDetails? by HttpValidationProblemDetails:$type=validation/httpValidation, ProblemDetails:$type=problem", Arm(result));
    }

    [Theory]
    // An arm without the pair stays as it is, the key or not.
    [InlineData("[HttpPost, ProducesResponseType<Denial>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", null)]
    [InlineData(Create, null)]
    [InlineData("[HttpPost, ProducesResponseType(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", null)]
    [InlineData("[HttpPost, ProducesResponseType<Denial>(400)] public ActionResult<Signal> Create(SignalDraft draft) => default!;", GlobalProblem)]
    public void The_Discriminator_Changes_Nothing_Else(string action, string? yaml)
    {
        var without = Extract(action, yaml: yaml);
        var with = Extract(action, yaml: (yaml ?? "responses:\n") + Discriminator);

        Assert.Equal(Arm(without), Arm(with));
        Assert.Equal(
            without.Diagnostics.Select(d => (d.Code, d.Subject, d.Message)),
            with.Diagnostics.Where(d => !d.Subject.StartsWith("responses.problemDiscriminator", StringComparison.Ordinal)).Select(d => (d.Code, d.Subject, d.Message)));
    }

    [Fact]
    public void The_Validation_Kind_Keeps_What_The_Other_Rules_Give_Errors()
    {
        // #343: the typed ValidationProblem under AddProblemDetails() has errors optional; next to
        // a declared ProblemDetails (a result type of both) the pair is split by the member.
        var result = Extract(
            "[HttpGet] public Results<Ok<Signal>, BadRequest<ProblemDetails>, ValidationProblem> Create() => default!;",
            "services.AddProblemDetails();",
            yaml: "responses:\n" + Discriminator);

        Assert.Equal("ProblemDetails|HttpValidationProblemDetails by HttpValidationProblemDetails:$type=validation/httpValidation, ProblemDetails:$type=problem", Arm(result));
        var errors = result.Model.Types.OfType<RecordType>().Single(t => t.Name == "HttpValidationProblemDetails").Fields.Single(f => f.WireName == "errors");
        Assert.True(errors.MayBeOmittedByServer);
    }
}
