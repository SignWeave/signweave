using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #343: where the backend calls <c>AddProblemDetails()</c>, a <c>TypedResults.ValidationProblem</c>
/// that a controller action returns arrives without <c>errors</c> (MVC's problem writer writes it
/// as a plain <c>ProblemDetails</c>, and without <c>[ApiController]</c> nothing writes it;
/// <c>ValidationProblemErrorsTests</c> of the .NET adapter measures it). The member is then
/// optional in <c>HttpValidationProblemDetails</c>, and so in <c>ValidationProblemDetails</c>,
/// which keeps deriving from it; <c>SW2029</c> names each such operation.
/// </summary>
public sealed class ValidationProblemErrorsTests
{
    private const string Typed = """
        [HttpPost("check")]
        public Results<Ok<Lantern>, ValidationProblem> Check(Lantern lantern) => default!;
        """;

    // AddProblemDetails() in a helper of the backend's own; any call in the source counts.
    private const string Helper = """
        public static class LanternSetup
        {
            public static IServiceCollection AddLanternProblems(this IServiceCollection services) => services.AddProblemDetails();

            public static string Name => "lantern";

            // Reads a member of the backend's own before AddProblemDetails(): not understood (#383).
            public static IServiceCollection AddLanternChecked(this IServiceCollection services)
            {
                var name = Name;
                return services.AddProblemDetails();
            }
        }
        """;

    /// <summary>Where the order of the calls is read (#368), as the messages say it.</summary>
    private const string OrderRule =
        "the order is read where the first call of AddProblemDetails() or AddControllers() (or AddControllersWithViews(), AddMvc(), AddMvcCore(), AddRazorPages()) "
        + "is made on Services of the builder that WebApplication.CreateBuilder() (or CreateSlimBuilder(), CreateEmptyBuilder()) creates, "
        + "in the method that creates it or in an extension method of the source that this method calls on that collection, "
        + "with only calls on the builder and its services before it, of the shared framework, and the source registers and implements no problem writer";

    /// <summary>
    /// The calls of <c>Startup.Configure</c>: <paramref name="before"/> and <paramref name="setup"/>
    /// around <c>AddControllers()</c>. Where something comes before it, the calls are made on
    /// <c>Services</c> of a builder the method creates, where "AddProblemDetails() first" can be
    /// read (#368); otherwise on the parameter, where MVC is read to come first.
    /// </summary>
    private static string Registrations(string before, string setup)
        => before.Length == 0
            ? $"services.AddControllers();\n{setup}"
            : $"var builder = WebApplication.CreateBuilder();\n{OnTheBuilder(before)}\nbuilder.Services.AddControllers();\n{OnTheBuilder(setup)}";

    private static string OnTheBuilder(string calls) => System.Text.RegularExpressions.Regex.Replace(calls, @"\bservices\b", "builder.Services");

    private static ExtractionResult Extract(
        string setup, string actions, string target = "typescript", string before = "", string attribute = "[ApiController]", string other = "", string? config = null)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;
            using SignWeave;

            namespace Lanterns;

            public sealed record Lantern(int Id, string Title);

            {{((setup + before).Contains("AddLantern", StringComparison.Ordinal) ? Helper : "")}}

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    {{Registrations(before, setup)}}
                }
            }

            {{attribute}}
            [Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                {{actions}}
            }

            {{other}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Lanterns",
            Target = target,
            Config = config is null ? null : SignWeave.Config.ConfigLoader.Parse(config),
        });
    }

    private static RecordType Record(ExtractionResult result, string name)
        => result.Model.Types.OfType<RecordType>().Single(t => t.Name == name);

    /// <summary>
    /// The <c>errors</c> member of a well-known type, its own or its base's, as the clients see it,
    /// e.g. <c>required</c> or <c>optional</c>.
    /// </summary>
    private static string Errors(ExtractionResult result, string name)
    {
        var record = Record(result, name);
        var field = record.Fields.SingleOrDefault(f => f.WireName == "errors");
        while (field is null && record.BaseType is { } baseId)
        {
            record = result.Model.Types.OfType<RecordType>().Single(t => t.Id == baseId);
            field = record.Fields.SingleOrDefault(f => f.WireName == "errors");
        }
        Assert.NotNull(field);
        return string.Join(" ", new[]
        {
            field.IsRequired ? "required" : "",
            field.MayBeOmittedByServer ? "optional" : "",
            field.IsNullable ? "nullable" : "",
        }.Where(s => s.Length > 0));
    }

    /// <summary>The framework's hierarchy: each validation problem with its base, and where <c>errors</c> is declared.</summary>
    private static void AssertHierarchy(ExtractionResult result)
    {
        Assert.Equal("ProblemDetails", Record(result, "HttpValidationProblemDetails").BaseType?.Value.Split('.')[^1]);
        Assert.Equal("HttpValidationProblemDetails", Record(result, "ValidationProblemDetails").BaseType?.Value.Split('.')[^1]);
        Assert.Equal(["errors"], Record(result, "HttpValidationProblemDetails").Fields.Select(f => f.WireName));
        Assert.Empty(Record(result, "ValidationProblemDetails").Fields);
    }

    /// <summary>The arm of a status as <c>Body|Body?</c>.</summary>
    private static string Arm(ExtractionResult result, string operation, int status)
    {
        var arm = result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.Single(r => r.StatusCode == status);
        return string.Join("|", arm.BodyTypes.Select(t => t is NamedTypeRef named ? named.Target.Value.Split('.')[^1] : "object")) + (arm.IsBodyOptional ? "?" : "");
    }

    private static IEnumerable<string> Warned(ExtractionResult result, string code = "SW2029")
        => result.Diagnostics.Where(d => d.Code == code).Select(d => d.Subject).Order(StringComparer.Ordinal);

    [Fact]
    public void Under_AddProblemDetails_The_Errors_Of_The_Typed_Validation_Problem_Are_Optional_And_Each_Operation_Is_Named()
    {
        var result = Extract("services.AddProblemDetails();", Typed + """

            [HttpPost("mark")]
            public ValidationProblem Mark() => default!;

            [HttpGet("{id:int}")]
            public Results<Ok<Lantern>, NotFound> Get(int id) => default!;
            """);

        // Absent, never null: optional, not nullable.
        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check", "Lanterns.Mark"], Warned(result));
        var warning = result.Diagnostics.First(d => d.Code == "SW2029").Message;
        Assert.Contains("AddProblemDetails()", warning, StringComparison.Ordinal);
        Assert.Contains("as a plain ProblemDetails, without errors", warning, StringComparison.Ordinal);
        Assert.Contains("ValidationProblem(ModelState)", warning, StringComparison.Ordinal);
        Assert.Contains("the automatic 400 of [ApiController]", warning, StringComparison.Ordinal);
        Assert.Contains("and the backend calls AddProblemDetails() after AddControllers(). ", warning, StringComparison.Ordinal);
        Assert.Contains("Where AddProblemDetails() comes first, the errors arrive, and the client keeps the types as declared where SignWeave reads that order: " + OrderRule + ". ", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public ValidationProblem Check() => default!;")]
    [InlineData("public Task<ValidationProblem> Check() => default!;")]
    [InlineData("public ValueTask<Results<Ok<Lantern>, ValidationProblem>> Check() => default!;")]
    [InlineData("public Task<Results<Ok<Lantern>, NotFound, ValidationProblem>> Check() => default!;")]
    [InlineData("public Results<Results<Ok<Lantern>, ValidationProblem>, NotFound> Check() => default!;")]
    public void Every_Way_The_Return_Type_Shows_The_Validation_Problem_Counts(string action)
    {
        var result = Extract("services.AddProblemDetails();", "[HttpPost(\"check\")] " + action);

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check"], Warned(result));
    }

    [Theory]
    [InlineData("services.AddLanternProblems();")]
    [InlineData("services.AddProblemDetails(o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions[\"node\"] = \"a\");")]
    [InlineData("services.AddProblemDetails(); app.UseStatusCodePages();")]
    public void AddProblemDetails_Counts_In_A_Helper_With_Options_And_Next_To_Status_Code_Pages(string setup)
    {
        var result = Extract(setup, Typed);

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check"], Warned(result));
    }

    [Fact]
    public void AddProblemDetails_Before_AddControllers_In_That_Method_Keeps_The_Errors_Required()
    {
        // There the errors arrive (measured, ProblemDetailsOrderTests), and the order is read (#368).
        var result = Extract("", Typed, before: "services.AddProblemDetails();");

        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    [Fact]
    public void Where_The_Order_Is_Not_Read_The_Errors_Stay_Optional_And_The_Warning_Says_When_It_Is()
    {
        // In a helper of the backend's own that reads a member of its own first (#383).
        var result = Extract("", Typed, before: "services.AddLanternChecked();");

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check"], Warned(result));
        var warning = result.Diagnostics.Single(d => d.Code == "SW2029").Message;
        Assert.Contains("and the backend calls AddProblemDetails(). Registered after AddControllers(), that makes ", warning, StringComparison.Ordinal);
        Assert.Contains(
            char.ToUpperInvariant(OrderRule[0]) + OrderRule[1..] + "; here it is not: Name before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework (in AddLanternChecked()); AddProblemDetails() called directly after the builder is created, before that, is read. "
            + "Where AddProblemDetails() comes first, the errors arrive, and the warning stays: set responses.problemDetailsOrder: beforeControllers in signweave.yaml, which SignWeave then believes, or accept the warning in a baseline. ",
            warning,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_Extension_Method_That_Calls_AddProblemDetails_First_Is_Followed()
    {
        // #383: read one level deep, as if it stood in Program.cs before AddControllers().
        var result = Extract("", Typed, before: "services.AddLanternProblems();");

        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    [Theory]
    [InlineData("")]
    [InlineData("app.UseStatusCodePages();")]
    public void Without_AddProblemDetails_The_Errors_Stay_Required(string setup)
    {
        var result = Extract(setup, Typed);

        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    [Fact]
    public void The_Validation_Problem_Of_Mvc_Keeps_Its_Base_And_Has_Its_Errors_Optional_With_It()
    {
        // MVC's ValidationProblemDetails derives from HttpValidationProblemDetails, as in the
        // framework: code that treats the one as the other keeps working, and the member is the
        // base's, optional for both.
        var result = Extract("services.AddProblemDetails();", Typed + """

            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound> Relight(Lantern lantern) => default!;
            """);

        AssertHierarchy(result);
        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check"], Warned(result));
    }

    [Fact]
    public void Without_A_Typed_Validation_Problem_Nothing_Changes()
    {
        var result = Extract("services.AddProblemDetails();", """
            [HttpPost("relight")]
            public Results<Ok<Lantern>, NotFound> Relight(Lantern lantern) => default!;

            [HttpPost("refuse")]
            public BadRequest<HttpValidationProblemDetails> Refuse() => default!;
            """);

        AssertHierarchy(result);
        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal("required", Errors(result, "ValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    [Fact]
    public void Without_ApiController_The_Warning_Says_The_400_Arrives_Empty()
    {
        // No writer takes the typed validation problem there: the 400 has no body (measured).
        // Both clients read an error arm's body only where one arrived (the round trips).
        var result = Extract("services.AddProblemDetails();", Typed.Replace("Lantern lantern", "[FromBody] Lantern lantern", StringComparison.Ordinal), attribute: "");

        Assert.Equal("optional", Errors(result, "HttpValidationProblemDetails"));
        var warning = result.Diagnostics.Single(d => d.Code == "SW2029").Message;
        Assert.Contains("without a body: outside [ApiController] the 400 arrives empty", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("plain ProblemDetails", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("automatic 400", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Excluded_Action_Changes_Nothing()
    {
        var result = Extract("services.AddProblemDetails();", """
            [HttpPost("check"), ClientExclude]
            public Results<Ok<Lantern>, ValidationProblem> Check(Lantern lantern) => default!;

            [HttpPost("refuse")]
            public BadRequest<HttpValidationProblemDetails> Refuse() => default!;
            """);

        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    [Fact]
    public void An_Action_Excluded_For_One_Target_Changes_Only_The_Clients_That_Have_It()
    {
        // Each target's extraction sees only its operations, as for the other notes a client's
        // operations make on its types (the problems written as problem JSON): the flag and the
        // warning follow the target's filter.
        const string Actions = """
            [HttpPost("check"), ClientExclude(Targets = new[] { "typescript" })]
            public Results<Ok<Lantern>, ValidationProblem> Check(Lantern lantern) => default!;

            [HttpPost("refuse")]
            public BadRequest<HttpValidationProblemDetails> Refuse() => default!;
            """;

        var typescript = Extract("services.AddProblemDetails();", Actions, target: "typescript");
        var dotnet = Extract("services.AddProblemDetails();", Actions, target: "dotnet");

        Assert.Equal("required", Errors(typescript, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(typescript));
        Assert.Equal("optional", Errors(dotnet, "HttpValidationProblemDetails"));
        Assert.Equal(["Lanterns.Check"], Warned(dotnet));
    }

    [Fact]
    public void A_Hub_That_Answers_With_Either_Type_Has_Its_Errors_Optional_As_Well()
    {
        // The types are one per client: a hub method that returns them shares the optional member.
        const string Hub = """
            public sealed class LampHub : Hub
            {
                public HttpValidationProblemDetails Last() => default!;
                public ValidationProblemDetails Mvc() => default!;
            }
            """;

        var widened = Extract("services.AddProblemDetails();", Typed, other: Hub);
        var unchanged = Extract("", Typed, other: Hub);

        var hub = Assert.Single(widened.Model.Hubs);
        Assert.Equal(
            ["HttpValidationProblemDetails", "ValidationProblemDetails"],
            hub.ServerMethods.Select(m => ((NamedTypeRef)m.ReturnType!).Target.Value.Split('.')[^1]).Order(StringComparer.Ordinal));
        Assert.Equal("optional", Errors(widened, "HttpValidationProblemDetails"));
        Assert.Equal("optional", Errors(widened, "ValidationProblemDetails"));
        Assert.Equal("required", Errors(unchanged, "HttpValidationProblemDetails"));
        Assert.Equal("required", Errors(unchanged, "ValidationProblemDetails"));
    }

    private const string Marked = """
        [HttpPost("{id:int}/mark")]
        public Results<Ok<Lantern>, BadRequest, ValidationProblem> Mark(int id) => default!;
        """;

    [Theory]
    [InlineData("services.AddProblemDetails(); app.UseStatusCodePages();", null)]
    [InlineData("services.AddProblemDetails();", "responses:\n  emptyErrorBody: problemDetails\n")]
    public void Next_To_An_Empty_BadRequest_The_Typed_Validation_Problem_Covers_The_Pages_Problem(string setup, string? config)
    {
        // The pages fill the empty 400 with a problem without errors, and the typed validation
        // problem arrives without them too (measured): HttpValidationProblemDetails with errors
        // optional is either, so the arm has no ProblemDetails next to it, and nothing warns SW2004.
        var result = Extract(setup, Marked, config: config);

        Assert.Equal("HttpValidationProblemDetails?", Arm(result, "Mark", 400));
        Assert.Empty(Warned(result, "SW2004"));
        Assert.Equal(["Lanterns.Mark"], Warned(result));
    }

    [Fact]
    public void Next_To_An_Empty_BadRequest_Without_AddProblemDetails_The_Union_Of_Issue_334_Stays()
    {
        // Pages declared by the config key, without the ProblemDetails service: the typed
        // validation problem arrives with its errors, the pages' problem without.
        var result = Extract("", Marked, config: "responses:\n  emptyErrorBody: problemDetails\n");

        Assert.Equal("ProblemDetails|HttpValidationProblemDetails?", Arm(result, "Mark", 400));
        // The pair is named once for the run (#358), not with SW2004 for the operation.
        Assert.Empty(Warned(result, "SW2004"));
        Assert.Equal(["responses.problemDiscriminator"], Warned(result, "SW2038"));
        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
    }

    [Fact]
    public void Next_To_An_Empty_BadRequest_With_AddProblemDetails_Before_AddControllers_The_Union_Of_Issue_334_Stays()
    {
        // The service's own writer writes the typed validation problem with its errors (#368),
        // the pages' problem has none: the two forms, as without AddProblemDetails().
        var result = Extract("app.UseStatusCodePages();", Marked, before: "services.AddProblemDetails();");

        Assert.Equal("ProblemDetails|HttpValidationProblemDetails?", Arm(result, "Mark", 400));
        Assert.Empty(Warned(result, "SW2004"));
        Assert.Equal(["responses.problemDiscriminator"], Warned(result, "SW2038"));
        Assert.Equal("required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Empty(Warned(result));
    }

    private const string Lamp = """
        public sealed record Lamp(int Id, string Shade);

        public sealed class DimProblem : HttpValidationProblemDetails
        {
            public string Dim { get; set; } = "";
        }
        """;

    private const string GlobalLamp = "responses:\n  global:\n    - type: Lanterns.Lamp\n      statuses: [400]\n";

    /// <summary>The forms of an arm as <c>Type:test</c>; null where the arm has none.</summary>
    private static string? Forms(ExtractionResult result, string operation, int status)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.Single(r => r.StatusCode == status).Forms is { } forms
            ? string.Join(" ", forms.Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.')[^1] + ":" + f.Test switch
            {
                null => "default",
                MemberTest member => "member " + member.Member,
                var test => test.GetType().Name,
            }))
            : null;

    [Theory]
    [InlineData("services.AddProblemDetails();", "HttpValidationProblemDetails")]
    [InlineData("", "HttpValidationProblemDetails")]
    [InlineData("services.AddProblemDetails();", "DimProblem")]
    [InlineData("", "DimProblem")]
    public void A_Validation_Problem_The_Action_Writes_As_Its_Value_Is_Told_Apart_By_Its_Errors(string setup, string problem)
    {
        // BadRequest<T> writes the object as it is, errors included (measured): the member is
        // evidence for this arm, although the type has it optional where the typed validation
        // problem of another action makes it so.
        var result = Extract(setup, Typed + $$"""

            [HttpPost("bad")]
            public Results<Ok<Lamp>, BadRequest<{{problem}}>> Bad() => default!;
            """, other: Lamp, config: GlobalLamp);

        Assert.Equal(setup.Length > 0 ? "optional" : "required", Errors(result, "HttpValidationProblemDetails"));
        Assert.Equal($"{problem}:member errors Lamp:member id", Forms(result, "Bad", 400));
        Assert.DoesNotContain("Lanterns.Bad", Warned(result, "SW2004"));
    }

    [Fact]
    public void The_Typed_Validation_Problem_Next_To_Another_Body_Is_Told_Apart_By_Its_Content_Type_Under_AddProblemDetails()
    {
        // Under AddProblemDetails() its answer arrives without errors: the member is no evidence
        // for it, its content type (application/problem+json) is. Where an annotation names the
        // type for the status as well, the arm holds the annotation's declaration, which says
        // nothing about the content type: nothing tells the validation problem apart from the
        // Lamp, and the arm is a union with SW2004 (documented in ADR 0035, #343). Without
        // AddProblemDetails() the errors arrive, and tell it apart in both. No body parameter:
        // no automatic 400 of model validation joins the arm.
        const string Actions = """
            [HttpPost("check")]
            public Results<Ok<Lamp>, ValidationProblem> Check() => default!;

            [HttpPost("mark")]
            [ProducesResponseType<HttpValidationProblemDetails>(400)]
            public Results<Ok<Lamp>, ValidationProblem> Mark() => default!;
            """;

        var under = Extract("services.AddProblemDetails();", Actions, other: Lamp, config: GlobalLamp);
        var without = Extract("", Actions, other: Lamp, config: GlobalLamp);

        Assert.Equal("HttpValidationProblemDetails:ProblemContentTypeTest Lamp:member id", Forms(under, "Check", 400));
        Assert.Null(Forms(under, "Mark", 400));
        Assert.Equal("HttpValidationProblemDetails|Lamp", Arm(under, "Mark", 400));
        Assert.Equal(["Lanterns.Mark"], Warned(under, "SW2004"));
        Assert.Equal("HttpValidationProblemDetails:member errors Lamp:member id", Forms(without, "Check", 400));
        Assert.Equal("HttpValidationProblemDetails:member errors Lamp:member id", Forms(without, "Mark", 400));
        Assert.Empty(Warned(without, "SW2004"));
    }

    [Fact]
    public void Model_Validations_Problem_Next_To_Another_Body_Is_Told_Apart_By_Its_Errors()
    {
        // The automatic 400 is written with its errors in every set-up.
        var result = Extract("services.AddProblemDetails();", Typed + """

            [HttpPost("relight")]
            public Results<Ok<Lamp>, NotFound> Relight(Lantern lantern) => default!;
            """, other: Lamp, config: GlobalLamp);

        Assert.Equal("optional", Errors(result, "ValidationProblemDetails"));
        Assert.Equal("ValidationProblemDetails:member errors Lamp:member id", Forms(result, "Relight", 400));
        Assert.DoesNotContain("Lanterns.Relight", Warned(result, "SW2004"));
    }
}
