using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #352: under <c>AddProblemDetails()</c>, registered after <c>AddControllers()</c>, MVC writes a
/// problem that a controller action hands to the problem writer (<c>ProblemHttpResult</c>,
/// <c>TypedResults.Problem</c>, <c>Results.Problem</c>) as a plain <c>ProblemDetails</c>: a
/// subclass of the backend's own loses its members (<c>ProblemSubclassMembersTests</c> of the .NET
/// adapter measures it). Where an arm of such an operation has the subclass, the members it and
/// its bases declare beyond the framework's types are optional in its response shape, and
/// <c>SW2037</c> names the operation. The arm stays as it is.
/// </summary>
public sealed class ProblemSubclassMembersTests
{
    private const string AddProblemDetails = "services.AddProblemDetails();";

    /// <summary>Where the order of the calls is read (#368, #383), as the messages say it.</summary>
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

    private static ExtractionResult Extract(string setup, string actions, string attribute = "[ApiController]", string more = "", string target = "typescript", string before = "", string? yaml = null)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using SignWeave;

            namespace Kiosk;

            public sealed record Lantern(int Id, string Name);

            public sealed record Lamp(int Id, string Shade);

            public class FlavorProblem : ProblemDetails
            {
                public required string Flavor { get; init; }
                public int? Heat { get; init; }
            }

            public sealed class SpicyProblem : FlavorProblem
            {
                public int Scoville { get; init; }
            }

            public sealed class DenialProblem : ProblemDetails
            {
                public string Reason { get; init; } = "";
            }

            public sealed class DimProblem : HttpValidationProblemDetails
            {
                public string Shade { get; init; } = "dim";
            }

            public sealed class TasteProblem : ProblemDetails
            {
                [JsonPropertyName("taste")] public string Flavor { get; init; } = "";
                [JsonIgnore] public string Secret { get; init; } = "";
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; init; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Count { get; init; }
            }

            public static class Make
            {
                public static FlavorProblem Flavor() => new() { Flavor = "sour", Heat = 3, Status = 409 };
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    {{Registrations(before, setup)}}
                }
            }

            {{more}}

            {{attribute}}
            [Route("kiosk")]
            public sealed class KioskController : ControllerBase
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
            Target = target,
            Config = yaml is null ? null : SignWeave.Config.ConfigLoader.Parse(yaml),
        });
    }

    /// <summary>The member of a record by its wire name, its own or its base's, as <c>required optional dropped nullable</c>.</summary>
    private static string Member(ExtractionResult result, string type, string wireName)
    {
        var record = result.Model.Types.OfType<RecordType>().Single(t => t.Name == type);
        var field = record.Fields.SingleOrDefault(f => (f.WireName ?? JsonCamel(f.Name)) == wireName);
        while (field is null && record.BaseType is { } baseId)
        {
            record = result.Model.Types.OfType<RecordType>().Single(t => t.Id == baseId);
            field = record.Fields.SingleOrDefault(f => (f.WireName ?? JsonCamel(f.Name)) == wireName);
        }
        Assert.NotNull(field);
        return string.Join(" ", new[]
        {
            field.IsExplicitlyRequired ? "required" : "",
            field.MayBeOmittedByServer ? "optional" : "",
            field.MayBeDroppedByServer ? "dropped" : "",
            field.IsNullable ? "nullable" : "",
        }.Where(s => s.Length > 0));
    }

    private static string JsonCamel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>The arm of a status as <c>Body|Body</c>; null where the status has no arm.</summary>
    private static string? Arm(ExtractionResult result, string operation, int status)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.SingleOrDefault(r => r.StatusCode == status) is not { } arm
            ? null
            : string.Join("|", arm.BodyTypes.Select(t => t is NamedTypeRef named ? named.Target.Value.Split('.')[^1] : "object"));

    private static IEnumerable<string> Subjects(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2037").Select(d => d.Subject);

    public static TheoryData<string, string> ThroughTheProblemWriter => new()
    {
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public async Task<Results<Ok<Lantern>, ProblemHttpResult>> Get() { await Task.Yield(); return TypedResults.Problem(Make.Flavor()); }" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public async ValueTask<ProblemHttpResult> Get() { await Task.Yield(); return TypedResults.Problem(Make.Flavor()); }" },
        // The return type says it; what the action returns is not read.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => Answer();\n private static Results<Ok<Lantern>, ProblemHttpResult> Answer() => TypedResults.Ok(new Lantern(1, \"a\"));" },
        // Next to a member of the return type that writes the problem as it is: either may answer.
        { AddProblemDetails, "[HttpGet(\"get\")] public Results<Ok<Lantern>, Conflict<FlavorProblem>, ProblemHttpResult> Get() => TypedResults.Conflict(Make.Flavor());" },
        // IResult: the call in a return statement, whatever its status.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem(Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => TypedResults.Problem(new FlavorProblem { Flavor = \"sour\", Status = 422 });" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() { var problem = Make.Flavor(); return problem.Heat > 2 ? Results.Problem(problem) : Results.Ok(); }" },
        // A problem of a base type may be the subclass at run time.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem((ProblemDetails)Make.Flavor());" },
        // The call in a helper of the backend's own, and a status code pages set-up.
        { "Problems.Add(services);", "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());" },
        { AddProblemDetails + " app.UseStatusCodePages();", "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());" },
    };

    [Theory]
    [MemberData(nameof(ThroughTheProblemWriter))]
    public void Through_The_Problem_Writer_The_Own_Members_Are_Optional_And_The_Operation_Is_Named(string setup, string action)
    {
        var result = Extract(setup, action, more: "public static class Problems { public static void Add(IServiceCollection services) => services.AddProblemDetails(); }");

        Assert.Equal("FlavorProblem", Arm(result, "Get", 409));
        // Absent, never null: optional in the response, required in a request as the server demands.
        Assert.Equal("required optional dropped", Member(result, "FlavorProblem", "flavor"));
        Assert.Equal("optional dropped nullable", Member(result, "FlavorProblem", "heat"));
        // The framework's members are the catalog's, as before.
        Assert.Equal("ProblemDetails", result.Model.Types.OfType<RecordType>().Single(t => t.Name == "FlavorProblem").BaseType!.Value.Value.Split('.')[^1]);
        Assert.Equal(["Kiosk.Get"], Subjects(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2004" or "SW2029");
    }

    public static TheoryData<string, string> OtherWays => new()
    {
        // Without AddProblemDetails() the members arrive.
        { "", "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(Make.Flavor());" },
        { "", "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem(Make.Flavor());" },
        // Written as it is: a typed result with a value, an ObjectResult, MVC's helpers.
        { AddProblemDetails, "[HttpGet(\"get\")] public Results<Ok<Lantern>, Conflict<FlavorProblem>> Get() => TypedResults.Conflict(Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public Results<Ok<Lantern>, JsonHttpResult<FlavorProblem>> Get() => TypedResults.Json(Make.Flavor(), statusCode: 409);" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IActionResult Get() => Conflict(Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IActionResult Get() => StatusCode(409, Make.Flavor());" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ActionResult<Lantern> Get() => new ObjectResult(Make.Flavor()) { StatusCode = 409 };" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Conflict(Make.Flavor());" },
        // MVC's Problem(…) and the overloads of the problem writer without an object build a plain ProblemDetails.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IActionResult Get() => Problem(\"sour\", statusCode: 409);" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => TypedResults.Problem(\"sour\", statusCode: 409);" },
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem(detail: \"sour\", statusCode: 409, extensions: new Dictionary<string, object?> { [\"flavor\"] = \"sour\" });" },
        // A problem of an unrelated type cannot be the subclass.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem(new DenialProblem());" },
        // Not the action's own return statement: not read.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Answer();\n private static IResult Answer() => Results.Problem(Make.Flavor());" },
        // The problem writer, but no subclass in an arm.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<ProblemDetails>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(Make.Flavor());" },
    };

    [Theory]
    [MemberData(nameof(OtherWays))]
    public void Any_Other_Way_Changes_Nothing(string setup, string action)
    {
        var result = Extract(setup, action);

        if (result.Model.Types.OfType<RecordType>().Any(t => t.Name == "FlavorProblem"))
        {
            Assert.Equal("required", Member(result, "FlavorProblem", "flavor"));
            Assert.Equal("nullable", Member(result, "FlavorProblem", "heat"));
        }
        Assert.DoesNotContain(result.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields), f => f.MayBeDroppedByServer);
        Assert.Empty(Subjects(result));
    }

    private const string FlavorThroughTheWriter = "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());";

    [Fact]
    public void The_Message_Says_What_Arrives_And_The_Ways_Out()
    {
        // AddProblemDetails() after AddControllers() in one method: the order is read (#368).
        var result = Extract(AddProblemDetails, FlavorThroughTheWriter);

        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Equal(
            "The action may answer FlavorProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), and the backend calls AddProblemDetails() after AddControllers(). "
            + "That makes ASP.NET Core write such a problem of a controller action "
            + "as a plain ProblemDetails: type, title, status, detail, instance and the extensions arrive, the members of the subclass do not. "
            + "So the client has the members FlavorProblem declares beyond ProblemDetails as optional, for every use of the type: undefined in TypeScript, null in .NET. "
            + "The client works either way. "
            + "Where AddProblemDetails() comes first, the members of the subclass arrive, and the client keeps the types as declared where SignWeave reads that order: " + OrderRule + ". "
            + "To have them on the wire, return the problem with a result that writes it as it is (TypedResults.Conflict(problem), an ObjectResult, Conflict(problem) of ControllerBase), "
            + "or put the values into its Extensions, which arrive in every set-up; "
            + "where an arm still declares the type next to the problem writer, as for a helper that writes the values into the Extensions of a plain ProblemDetails, the warning stays: accept it in a baseline.",
            message);
        Assert.Equal("optional dropped", Member(result, "FlavorProblem", "flavor").Replace("required ", "", StringComparison.Ordinal));
    }

    [Fact]
    public void Where_The_Order_Is_Not_Read_The_Message_Says_When_It_Is()
    {
        // In a helper of the backend's own, which is not followed (#368).
        var result = Extract("Problems.Add(services);", FlavorThroughTheWriter, more: "public static class Problems { public static void Add(IServiceCollection services) => services.AddProblemDetails(); }");

        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.StartsWith(
            "The action may answer FlavorProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), and the backend calls AddProblemDetails(). "
            + "Registered after AddControllers(), that makes ASP.NET Core write such a problem of a controller action as a plain ProblemDetails",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "The client works either way. "
            + char.ToUpperInvariant(OrderRule[0]) + OrderRule[1..] + "; here it is not: AddProblemDetails() and AddControllers() are not all called in one method. "
            + "Where AddProblemDetails() comes first, the members of the subclass arrive, and the warning stays: set responses.problemDetailsOrder: beforeControllers in signweave.yaml, which SignWeave then believes, or accept the warning in a baseline. "
            + "To have them on the wire, ",
            message,
            StringComparison.Ordinal);
    }

    private const string UnreadHelper = "public static class Problems { public static void Add(IServiceCollection services) => services.AddProblemDetails(); }";

    private static IEnumerable<string> Codes(ExtractionResult result) => result.Diagnostics.Select(d => d.Code).Distinct().Order(StringComparer.Ordinal);

    [Fact]
    public void Where_The_Order_Is_Not_Read_The_Key_Says_It()
    {
        // #383: the key is believed, without the reason of an unread order.
        var before = Extract("Problems.Add(services);", FlavorThroughTheWriter, more: UnreadHelper, yaml: "responses:\n  problemDetailsOrder: beforeControllers\n");
        var after = Extract("Problems.Add(services);", FlavorThroughTheWriter, more: UnreadHelper, yaml: "responses:\n  problemDetailsOrder: afterControllers\n");

        Assert.DoesNotContain("SW2037", Codes(before));
        Assert.Equal("required", Member(before, "FlavorProblem", "flavor"));
        var message = Assert.Single(after.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.StartsWith(
            "The action may answer FlavorProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), "
            + "and responses.problemDetailsOrder says the backend calls AddProblemDetails() after AddControllers(). That makes ASP.NET Core write",
            message,
            StringComparison.Ordinal);
        Assert.Contains(
            "Where AddProblemDetails() comes first, the members of the subclass arrive; then set responses.problemDetailsOrder to beforeControllers, and the client keeps the types as declared. ",
            message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("here it is not", message, StringComparison.Ordinal);
        Assert.Equal("optional dropped", Member(after, "FlavorProblem", "flavor").Replace("required ", "", StringComparison.Ordinal));
        Assert.DoesNotContain("SW5008", Codes(before).Concat(Codes(after)));
    }

    [Fact]
    public void A_Key_That_Contradicts_An_Order_The_Source_Shows_Wins_And_Is_Reported()
    {
        // The source shows MVC first; the key says before.
        var before = Extract(AddProblemDetails, FlavorThroughTheWriter, yaml: "responses:\n  problemDetailsOrder: beforeControllers\n");
        // The source shows AddProblemDetails() first; the key says after.
        var after = Extract("", FlavorThroughTheWriter, before: AddProblemDetails, yaml: "responses:\n  problemDetailsOrder: afterControllers\n");

        Assert.Equal("required", Member(before, "FlavorProblem", "flavor"));
        Assert.DoesNotContain("SW2037", Codes(before));
        var contradiction = Assert.Single(before.Diagnostics, d => d.Code == "SW5008");
        Assert.Equal("responses.problemDetailsOrder", contradiction.Subject);
        Assert.Equal(
            "responses.problemDetailsOrder is beforeControllers, but the backend's source calls AddControllers() (or a sibling) before AddProblemDetails(), in a form SignWeave reads with certainty: "
            + "MVC's problem writer comes first, and a problem a controller action hands to the problem writer arrives without the members of a subclass, its discriminator and errors. "
            + "The key is applied: the client requires those members, and reads undefined in TypeScript or null in a member .NET has as non-nullable where they do not arrive. "
            + "Correct the key to afterControllers, or remove it to follow the source.",
            contradiction.Message);

        Assert.Equal("optional dropped", Member(after, "FlavorProblem", "flavor").Replace("required ", "", StringComparison.Ordinal));
        Assert.Contains("SW2037", Codes(after));
        Assert.StartsWith("responses.problemDetailsOrder is afterControllers, but the backend's source calls AddProblemDetails() before AddControllers()", Assert.Single(after.Diagnostics, d => d.Code == "SW5008").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Key_That_Agrees_With_The_Source_Changes_Nothing()
    {
        var agrees = Extract("", FlavorThroughTheWriter, before: AddProblemDetails, yaml: "responses:\n  problemDetailsOrder: beforeControllers\n");
        var read = Extract("", FlavorThroughTheWriter, before: AddProblemDetails);

        Assert.Equal(Member(read, "FlavorProblem", "flavor"), Member(agrees, "FlavorProblem", "flavor"));
        Assert.Equal(Codes(read), Codes(agrees));
    }

    [Fact]
    public void Where_The_Source_Shows_No_AddProblemDetails_The_Key_Is_Believed()
    {
        // #383: AddProblemDetails() in a package or a referenced project is not seen; the key says it.
        var unseen = Extract("", FlavorThroughTheWriter);
        var after = Extract("", FlavorThroughTheWriter, yaml: "responses:\n  problemDetailsOrder: afterControllers\n");
        var before = Extract("", FlavorThroughTheWriter, yaml: "responses:\n  problemDetailsOrder: beforeControllers\n");

        Assert.Equal("required", Member(unseen, "FlavorProblem", "flavor"));
        Assert.DoesNotContain("SW2037", Codes(unseen));
        Assert.Equal("optional dropped", Member(after, "FlavorProblem", "flavor").Replace("required ", "", StringComparison.Ordinal));
        Assert.StartsWith(
            "The action may answer FlavorProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), "
            + "and responses.problemDetailsOrder says the backend calls AddProblemDetails() after AddControllers().",
            Assert.Single(after.Diagnostics, d => d.Code == "SW2037").Message,
            StringComparison.Ordinal);
        Assert.Equal("required", Member(before, "FlavorProblem", "flavor"));
        Assert.DoesNotContain("SW2037", Codes(before));
        Assert.DoesNotContain("SW5002", Codes(after).Concat(Codes(before)));
        Assert.DoesNotContain("SW5008", Codes(after).Concat(Codes(before)));
    }

    [Fact]
    public void Outside_ApiController_The_Message_Says_That_No_Body_Arrives()
    {
        // No body arrives there, so the extensions are no way out.
        var result = Extract(AddProblemDetails, FlavorThroughTheWriter, attribute: "");

        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Equal(
            "The action may answer FlavorProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), and the backend calls AddProblemDetails() after AddControllers(). "
            + "That makes ASP.NET Core write such a problem of a controller action "
            + "without a body: outside [ApiController] the answer arrives empty. "
            + "So the client has the members FlavorProblem declares beyond ProblemDetails as optional, for every use of the type: undefined in TypeScript, null in .NET. "
            + "The client works either way. "
            + "Where AddProblemDetails() comes first, the problem arrives, and the client keeps the types as declared where SignWeave reads that order: " + OrderRule + ". "
            + "To have it on the wire, return the problem with a result that writes it as it is (TypedResults.Conflict(problem), an ObjectResult, Conflict(problem) of ControllerBase).",
            message);
    }

    public static TheoryData<string> BeforeAddControllers => new()
    {
        // The service's own writer writes the members and errors (#368, ProblemDetailsOrderTests).
        FlavorThroughTheWriter,
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public IResult Get() => Results.Problem(Make.Flavor());",
        "[HttpGet(\"get\"), ProducesResponseType<HttpValidationProblemDetails>(422)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(new HttpValidationProblemDetails { Status = 422 });",
        "[HttpGet(\"get\"), ProducesResponseType<DimProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(new DimProblem());",
        // #367 in this order.
        "[HttpPost(\"upload\"), ProducesResponseType<HttpValidationProblemDetails>(400)] public Results<Created<Lantern>, ProblemHttpResult> Upload(IFormFile file) => TypedResults.Problem(new HttpValidationProblemDetails { Status = 400 });",
    };

    [Theory]
    [MemberData(nameof(BeforeAddControllers))]
    public void Registered_Before_AddControllers_In_That_Method_The_Members_Stay_As_Declared(string action)
    {
        var result = Extract("", action, before: AddProblemDetails);
        var without = Extract("", action);

        Assert.Empty(Subjects(result));
        Assert.DoesNotContain(result.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields), f => f.MayBeDroppedByServer);
        Assert.Equal(
            without.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields.Select(f => (t.Name, f.Name, f.IsRequired, f.MayBeOmittedByServer, f.IsNullable))),
            result.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields.Select(f => (t.Name, f.Name, f.IsRequired, f.MayBeOmittedByServer, f.IsNullable))));
    }

    [Fact]
    public void Registered_Before_AddControllers_A_Polymorphic_Problem_Is_Still_Said_To_Lack_Its_Discriminator()
    {
        // The service's own writer writes the variant's members, but no discriminator either
        // (#363 is about that): the problem stays as in the other order, and the message says why.
        const string Action = "[HttpGet(\"get\"), ProducesResponseType<PolyProblem>(409), ProducesResponseType<FlavorProblem>(422)] public ProblemHttpResult Get() => TypedResults.Problem(new HotProblem { Taste = \"x\", Glow = 2 });";
        var result = Extract("", Action, more: PolyTypes, before: AddProblemDetails);

        Assert.Equal("required optional dropped", Member(result, "PolyProblem", "taste"));
        Assert.Equal("optional dropped", Member(result, "HotProblem", "glow"));
        // The subclass that is not polymorphic has its members.
        Assert.Equal("required", Member(result, "FlavorProblem", "flavor"));
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Equal(
            "The action may answer PolyProblem through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), and the backend calls AddProblemDetails() before AddControllers(). "
            + "That makes ASP.NET Core write such a problem of a controller action as its own type: the members of the variant arrive, the discriminator does not. "
            + "PolyProblem arrives without its discriminator: a TypeScript client that narrows on it finds no branch, and the .NET client reads the answer as the base type. "
            + "The client has the members PolyProblem declares beyond ProblemDetails, and those of every type PolyProblem lists as optional, for every use of the type: undefined in TypeScript, null in .NET, as in the other order of the calls. "
            + "The client works either way. To have the discriminator on the wire, return the problem with a result that writes it as it is (TypedResults.Conflict(problem), an ObjectResult, Conflict(problem) of ControllerBase).",
            message);
    }


    [Fact]
    public void A_Generic_Subclass_Is_Named_As_The_Arm_Has_It()
    {
        var result = Extract(
            AddProblemDetails,
            "[HttpGet(\"get\"), ProducesResponseType<GenericProblem<Lamp>>(409)] public ProblemHttpResult Get() => TypedResults.Problem(new GenericProblem<Lamp>());",
            more: "public sealed class GenericProblem<T> : ProblemDetails { public T? Item { get; init; } }");

        Assert.StartsWith("The action may answer GenericProblem<Lamp> through the problem writer", Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message, StringComparison.Ordinal);
        Assert.Contains("So the client has the members GenericProblem<Lamp> declares beyond ProblemDetails as optional", Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message, StringComparison.Ordinal);
    }

    private const string PolyTypes = """
        [JsonPolymorphic, JsonDerivedType(typeof(PolyProblem), "base"), JsonDerivedType(typeof(HotProblem), "hot")]
        public class PolyProblem : ProblemDetails { public required string Taste { get; init; } }

        public sealed class HotProblem : PolyProblem { public int Glow { get; init; } }
        """;

    [Fact]
    public void A_Polymorphic_Subclass_Has_The_Members_Of_Every_Variant_Optional_And_Is_Said_To_Lack_Its_Discriminator()
    {
        // The problem writer writes whichever variant as a plain problem: no $type, none of
        // the variants' own members. The union stays as it is.
        const string Action = "[HttpGet(\"get\"), ProducesResponseType<PolyProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(new HotProblem { Taste = \"x\", Glow = 2 });";
        var result = Extract(AddProblemDetails, Action, more: PolyTypes);
        var without = Extract("", Action, more: PolyTypes);

        Assert.Equal("required optional dropped", Member(result, "PolyProblem", "taste"));
        Assert.Equal("optional dropped", Member(result, "HotProblem", "glow"));
        Assert.Equal("required", Member(without, "PolyProblem", "taste"));
        Assert.Equal("", Member(without, "HotProblem", "glow"));
        Assert.Equal(
            without.Model.Types.OfType<UnionType>().Single().Variants.Select(v => (v.Target, v.Discriminator, v.DiscriminatorKind)),
            result.Model.Types.OfType<UnionType>().Single().Variants.Select(v => (v.Target, v.Discriminator, v.DiscriminatorKind)));

        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Contains("the extensions arrive, the members of the subclass and the discriminator do not. ", message, StringComparison.Ordinal);
        Assert.Contains("So the client has the members PolyProblem declares beyond ProblemDetails, and those of every type PolyProblem lists as optional", message, StringComparison.Ordinal);
        Assert.Contains("PolyProblem arrives without its discriminator in either order of the calls: a TypeScript client that narrows on it finds no branch, and the .NET client reads the answer as the base type. ", message, StringComparison.Ordinal);
        Assert.Contains("Where AddProblemDetails() comes first, the members of the subclass arrive, ", message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> ValidationProblemsThroughTheProblemWriter => new()
    {
        { "HttpValidationProblemDetails", "[HttpGet(\"get\"), ProducesResponseType<HttpValidationProblemDetails>(422)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { [\"a\"] = [\"b\"] }) { Status = 422 });" },
        { "ValidationProblemDetails", "[HttpGet(\"get\"), ProducesResponseType<ValidationProblemDetails>(422)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(new ValidationProblemDetails { Status = 422 });" },
        { "HttpValidationProblemDetails", "[HttpGet(\"get\"), ProducesResponseType<HttpValidationProblemDetails>(422)] public IResult Get() => Results.Problem(new HttpValidationProblemDetails { Status = 422 });" },
        // The status of model validation, where the action has none.
        { "ValidationProblemDetails", "[HttpGet(\"get\"), ProducesResponseType<ValidationProblemDetails>(400)] public ProblemHttpResult Get() => TypedResults.Problem(new ValidationProblemDetails { Status = 400 });" },
    };

    [Theory]
    [MemberData(nameof(ValidationProblemsThroughTheProblemWriter))]
    public void A_Validation_Problem_Of_The_Framework_Through_The_Problem_Writer_Has_Its_Errors_Optional(string type, string action)
    {
        var result = Extract(AddProblemDetails, action);

        Assert.Equal("optional", Member(result, "HttpValidationProblemDetails", "errors"));
        Assert.DoesNotContain(result.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields), f => f.MayBeDroppedByServer);
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.StartsWith($"The action may answer {type} through the problem writer", message, StringComparison.Ordinal);
        Assert.Contains("the extensions arrive, errors do not. ", message, StringComparison.Ordinal);
        Assert.Contains("So the client has errors of the validation problems, HttpValidationProblemDetails and ValidationProblemDetails, which derives from it as optional", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Extensions", message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2029");
    }

    public static TheoryData<string, string> ValidationProblemsElsewhere => new()
    {
        // Model validation's own arm, next to the problem writer: MVC writes it with its errors.
        // Nothing of the action's own says it answers a validation problem there (#367).
        { AddProblemDetails, "[HttpPost(\"post\")] public Results<Ok<Lantern>, ProblemHttpResult> Post(Lantern lantern) => TypedResults.Ok(lantern);" },
        { AddProblemDetails, "[HttpPost(\"post\")] public ProblemHttpResult Post(Lantern lantern) => Problems.Invalid();" },
        // A problem of a base type may be anything, but does not make model validation's arm the action's.
        { AddProblemDetails, "[HttpPost(\"post\")] public IResult Post(Lantern lantern) => Results.Problem(new ProblemDetails { Status = 400 });" },
        { AddProblemDetails, "[HttpPost(\"post\"), ProducesResponseType<ProblemDetails>(400)] public IResult Post(Lantern lantern) => Results.Problem(new ProblemDetails { Status = 400 });" },
        // A validation problem the action writes as it is.
        { AddProblemDetails, "[HttpPost(\"post\")] public Results<Ok<Lantern>, BadRequest<HttpValidationProblemDetails>> Post(Lantern lantern) => TypedResults.BadRequest(new HttpValidationProblemDetails());" },
        // Without the problem writer.
        { AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<HttpValidationProblemDetails>(422)] public IResult Get() => Results.Json(new HttpValidationProblemDetails(), statusCode: 422);" },
        { AddProblemDetails, "[HttpPost(\"post\")] public IActionResult Post(Lantern lantern) => ValidationProblem(ModelState);" },
        // Without AddProblemDetails().
        { "", "[HttpGet(\"get\"), ProducesResponseType<HttpValidationProblemDetails>(422)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(new HttpValidationProblemDetails { Status = 422 });" },
    };

    [Theory]
    [MemberData(nameof(ValidationProblemsElsewhere))]
    public void A_Validation_Problem_Elsewhere_Keeps_Its_Errors(string setup, string action)
    {
        var result = Extract(setup, action, more: InvalidHelper);

        if (result.Model.Types.OfType<RecordType>().Any(t => t.Name == "HttpValidationProblemDetails"))
            Assert.Equal("", Member(result, "HttpValidationProblemDetails", "errors"));
        Assert.Empty(Subjects(result));
    }

    /// <summary>A helper of the backend's own that hands a validation problem to the problem writer.</summary>
    private const string InvalidHelper = "public static class Problems { public static ProblemHttpResult Invalid() => TypedResults.Problem(new HttpValidationProblemDetails { Status = 400 }); }";

    public static TheoryData<string, string> ValidationProblemsAtModelValidationsStatus => new()
    {
        // #367: the action declares the validation problem for 400 itself and may answer it
        // through the problem writer, next to model validation.
        { "HttpValidationProblemDetails", "[HttpPost(\"upload\"), ProducesResponseType<HttpValidationProblemDetails>(400, \"application/problem+json\")] public Results<Created<Lantern>, ProblemHttpResult> Upload(IFormFile file) => file.Length == 0 ? TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { [\"file\"] = [\"Empty.\"] }) { Status = 400 }) : TypedResults.Created(\"/kiosk/2\", new Lantern(2, file.FileName));" },
        { "ValidationProblemDetails", "[HttpPost(\"post\"), ProducesResponseType<ValidationProblemDetails>(400)] public Results<Ok<Lantern>, ProblemHttpResult> Post(Lantern lantern) => TypedResults.Ok(lantern);" },
        // The same through a helper that returns ProblemHttpResult: the return type says it.
        { "HttpValidationProblemDetails", "[HttpPost(\"post\"), ProducesResponseType<HttpValidationProblemDetails>(400)] public ProblemHttpResult Post(Lantern lantern) => Problems.Invalid();" },
        // A return statement that hands the problem writer a validation problem: its 400 is model validation's arm.
        { "ValidationProblemDetails", "[HttpPost(\"post\")] public Results<Ok<Lantern>, ProblemHttpResult> Post(Lantern lantern) => TypedResults.Problem(new HttpValidationProblemDetails { Status = 400 });" },
        { "ValidationProblemDetails", "[HttpPost(\"post\")] public IResult Post(Lantern lantern) => Results.Problem(new ValidationProblemDetails { Status = 400 });" },
        // An action returning IResult that hands it HttpValidationProblemDetails, a base of model
        // validation's ValidationProblemDetails: in a block, as an expression body, both calls.
        { "ValidationProblemDetails", "[HttpPost(\"upload\")] public IResult Upload(IFormFile file) { if (file.Length == 0) return Results.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { [\"file\"] = [\"Empty.\"] }) { Status = 400 }); return Results.Ok(new Lantern(2, file.FileName)); }" },
        { "ValidationProblemDetails", "[HttpPost(\"upload\")] public IResult Upload(IFormFile file) { if (file.Length == 0) return TypedResults.Problem(new HttpValidationProblemDetails { Status = 400 }); return TypedResults.Ok(new Lantern(2, file.FileName)); }" },
        { "ValidationProblemDetails", "[HttpPost(\"upload\")] public IResult Upload(IFormFile file) => file.Length == 0 ? Results.Problem(new HttpValidationProblemDetails { Status = 400 }) : Results.Ok(new Lantern(2, file.FileName));" },
    };

    [Theory]
    [MemberData(nameof(ValidationProblemsAtModelValidationsStatus))]
    public void A_Validation_Problem_The_Action_Answers_Through_The_Problem_Writer_Has_Its_Errors_Optional_Also_At_Model_Validations_Status(string type, string action)
    {
        var result = Extract(AddProblemDetails, action, more: InvalidHelper);
        var without = Extract("", action, more: InvalidHelper);

        Assert.Equal("optional", Member(result, "HttpValidationProblemDetails", "errors"));
        Assert.Equal("", Member(without, "HttpValidationProblemDetails", "errors"));
        // The arm stays as it is.
        var operation = result.Model.Rest.Single().Operations.Single().Name;
        Assert.Equal(type, Arm(result, operation, 400));
        Assert.Equal(Arm(without, operation, 400), Arm(result, operation, 400));
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Equal($"Kiosk.{operation}", Assert.Single(Subjects(result)));
        Assert.StartsWith($"The action may answer {type} through the problem writer", message, StringComparison.Ordinal);
        Assert.Contains("the extensions arrive, errors do not. ", message, StringComparison.Ordinal);
        // The result of that status writes it as it is.
        Assert.Contains("(TypedResults.BadRequest(problem), an ObjectResult, BadRequest(problem) of ControllerBase)", message, StringComparison.Ordinal);
        Assert.Empty(Subjects(without));
    }

    [Fact]
    public void The_Typed_Validation_Problem_Next_To_The_Problem_Writer_Is_Said_Once()
    {
        // #343 names it already; the problem writer adds nothing for that arm.
        var result = Extract(AddProblemDetails, "[HttpGet(\"get\")] public Results<Ok<Lantern>, ValidationProblem, ProblemHttpResult> Get() => TypedResults.ValidationProblem(new Dictionary<string, string[]>());");

        Assert.Single(result.Diagnostics, d => d.Code == "SW2029");
        Assert.Empty(Subjects(result));
    }

    [Fact]
    public void A_Subclass_Of_A_Subclass_Has_The_Members_Of_Both_Optional()
    {
        var result = Extract(AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<SpicyProblem>(409), ProducesResponseType<DenialProblem>(403)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());");

        Assert.Equal("optional dropped", Member(result, "SpicyProblem", "scoville"));
        Assert.Equal("required optional dropped", Member(result, "FlavorProblem", "flavor"));
        Assert.Equal("optional dropped nullable", Member(result, "FlavorProblem", "heat"));
        Assert.Equal("optional dropped", Member(result, "DenialProblem", "reason"));
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.StartsWith("The action may answer DenialProblem and SpicyProblem through the problem writer", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Call_Reaches_Only_The_Arms_Of_A_Related_Type()
    {
        // The call hands a FlavorProblem: the arm of a SpicyProblem (derived from it) may be it,
        // the DenialProblem's cannot.
        var result = Extract(AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<SpicyProblem>(409), ProducesResponseType<DenialProblem>(403)] public IResult Get() => Results.Problem(Make.Flavor());");

        Assert.Equal("optional dropped", Member(result, "SpicyProblem", "scoville"));
        Assert.Equal("", Member(result, "DenialProblem", "reason"));
        Assert.StartsWith("The action may answer SpicyProblem through", Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Subclass_Of_The_Validation_Problem_Loses_Its_Errors_Too()
    {
        var result = Extract(AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<DimProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(new DimProblem());");

        Assert.Equal("optional dropped", Member(result, "DimProblem", "shade"));
        // The framework's member, optional through the flag of #343; not nullable.
        Assert.Equal("optional", Member(result, "DimProblem", "errors"));
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2037").Message;
        Assert.Contains("the extensions arrive, the members of the subclass and errors do not. ", message, StringComparison.Ordinal);
        Assert.Contains("So the client has the members DimProblem declares beyond ProblemDetails, and errors of the validation problems, HttpValidationProblemDetails and ValidationProblemDetails, which derives from it as optional", message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2029");
    }

    [Fact]
    public void Wire_Names_Ignored_And_Conditional_Members()
    {
        var result = Extract(AddProblemDetails, "[HttpGet(\"get\"), ProducesResponseType<TasteProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(new TasteProblem());");

        // A wire name of its own is the member's; the ignored one is no member.
        Assert.Equal("optional dropped", Member(result, "TasteProblem", "taste"));
        Assert.DoesNotContain(result.Model.Types.OfType<RecordType>().Single(t => t.Name == "TasteProblem").Fields, f => f.Name == "Secret");
        // A member an ignore condition leaves out is optional already, and stays as it is.
        Assert.Equal("optional nullable", Member(result, "TasteProblem", "note"));
        Assert.Equal("optional", Member(result, "TasteProblem", "count"));
    }

    [Fact]
    public void The_Type_Is_One_For_Every_Use_A_Request_Body_Keeps_What_The_Server_Demands()
    {
        // The flavor problem is also the body of a request: the response shape has it optional,
        // the request shape keeps it required (ADR 0033), as the server refuses a body without it.
        var result = Extract(AddProblemDetails, """
            [HttpGet("get"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());
            [HttpPost("taste")] public Ok<FlavorProblem> Taste(FlavorProblem problem) => TypedResults.Ok(problem);
            """);

        var flavor = result.Model.Types.OfType<RecordType>().Single(t => t.Name == "FlavorProblem").Fields.Single(f => f.Name == "Flavor");
        Assert.True(TypeShapes.IsOptionalIn(flavor, TypeDirections.Received));
        Assert.False(TypeShapes.IsOptionalIn(flavor, TypeDirections.Sent));
        Assert.Equal(["Kiosk.Get"], Subjects(result));
    }

    [Fact]
    public void A_Hub_That_Uses_The_Type_Has_It_As_Well_Without_Another_Warning()
    {
        // The type is one per client; what the problem writer drops is no difference of the
        // hubs' JSON options, so the hub member is not left out (#62) and nothing else is said.
        const string Action = "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());";
        const string Hub = "public sealed class TastingHub : Microsoft.AspNetCore.SignalR.Hub { public FlavorProblem Last() => Make.Flavor(); }";
        var widened = Extract(AddProblemDetails, Action, more: Hub);
        var unchanged = Extract("", Action, more: Hub);

        Assert.Equal("Last", Assert.Single(Assert.Single(widened.Model.Hubs).ServerMethods).Name);
        Assert.Equal("required optional dropped", Member(widened, "FlavorProblem", "flavor"));
        Assert.Equal("required", Member(unchanged, "FlavorProblem", "flavor"));
        Assert.Equal(
            unchanged.Diagnostics.Select(d => d.Text).Order(StringComparer.Ordinal),
            widened.Diagnostics.Where(d => d.Code != "SW2037").Select(d => d.Text).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Elsewhere_The_Members_Still_Tell_The_Forms_Apart()
    {
        // Relight writes the flavor problem as it is, next to a lamp of the status: the forms are
        // told apart by flavor, which arrives there, although the type has it optional now.
        const string relight = "[HttpPost(\"relight\"), ProducesResponseType<Lamp>(409)] public Results<Ok<Lantern>, Conflict<FlavorProblem>, JsonHttpResult<Lamp>> Relight() => TypedResults.Conflict(Make.Flavor());";
        var result = Extract(AddProblemDetails, relight + "\n [HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409)] public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());");
        var without = Extract(AddProblemDetails, relight);

        static string Forms(ExtractionResult r) => string.Join(", ", r.Model.Rest.Single().Operations.Single(o => o.Name == "Relight").Responses.Single(r => r.StatusCode == 409).Forms!
            .Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.')[^1] + ":" + (f.Test as MemberTest)?.Member));
        Assert.Equal("required optional dropped", Member(result, "FlavorProblem", "flavor"));
        Assert.Equal(Forms(without), Forms(result));
        Assert.Contains("FlavorProblem:flavor", Forms(result), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    private static string? Forms(ExtractionResult result, int status = 409)
        => result.Model.Rest.Single().Operations.Single().Responses.Single(r => r.StatusCode == status).Forms is not { } forms
            ? null
            : string.Join(", ", forms.Select(f => ((NamedTypeRef)f.Type).Target.Value.Split('.')[^1] + ":" + f.Test switch
            {
                MemberTest member => member.Member,
                ProblemContentTypeTest => "problem+json",
                null => "default",
                var other => other.GetType().Name,
            }));

    public static TheoryData<string> ProblemWriterNextToJson => new()
    {
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(Make.Flavor());",
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)] public Results<Ok<Lantern>, ProblemHttpResult, Conflict<Lamp>> Get() => TypedResults.Conflict(new Lamp(1, \"red\"));",
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)] public async Task<ProblemHttpResult> Get() { await Task.Yield(); return TypedResults.Problem(Make.Flavor()); }",
    };

    [Theory]
    [MemberData(nameof(ProblemWriterNextToJson))]
    public void Where_The_Answer_May_Lack_Them_The_Content_Type_Tells_The_Problem_Apart(string action)
    {
        // The problem writer writes the flavor problem as application/problem+json in every
        // set-up, the lamp is JSON: the content type tells them apart (ADR 0038).
        var result = Extract(AddProblemDetails, action);
        var without = Extract("", action);

        Assert.Equal("FlavorProblem:flavor, Lamp:id", Forms(without));
        Assert.Equal("FlavorProblem:problem+json, Lamp:id", Forms(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    public static TheoryData<string> NoContentTypeTellsThemApart => new()
    {
        // Two problems, both problem+json.
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409), ProducesResponseType<DenialProblem>(409)] public Results<Ok<Lantern>, ProblemHttpResult> Get() => TypedResults.Problem(Make.Flavor());",
        // Another result of the return type writes the problem as JSON.
        "[HttpGet(\"get\"), ProducesResponseType<Lamp>(409)] public Results<Ok<Lantern>, ProblemHttpResult, Conflict<FlavorProblem>> Get() => TypedResults.Conflict(Make.Flavor());",
        // The action's code may write it as JSON as well: the return type does not say.
        "[HttpGet(\"get\"), ProducesResponseType<FlavorProblem>(409), ProducesResponseType<Lamp>(409)] public IResult Get() => Results.Problem(Make.Flavor());",
    };

    [Theory]
    [MemberData(nameof(NoContentTypeTellsThemApart))]
    public void Where_The_Content_Type_Does_Not_Separate_Them_Nothing_Tells_Them_Apart(string action)
    {
        var result = Extract(AddProblemDetails, action);

        Assert.Null(Forms(result));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2004");
        Assert.Equal(["Kiosk.Get"], Subjects(result));
    }

    [Fact]
    public void An_Action_Excluded_For_One_Target_Changes_Only_The_Clients_That_Have_It()
    {
        const string Actions = """
            [HttpGet("get"), ProducesResponseType<FlavorProblem>(409), ClientExclude(Targets = new[] { "typescript" })]
            public ProblemHttpResult Get() => TypedResults.Problem(Make.Flavor());

            [HttpGet("other")]
            public Results<Ok<Lantern>, Conflict<FlavorProblem>> Other() => TypedResults.Conflict(Make.Flavor());
            """;

        var typescript = Extract(AddProblemDetails, Actions, target: "typescript");
        var dotnet = Extract(AddProblemDetails, Actions, target: "dotnet");

        Assert.Equal("required", Member(typescript, "FlavorProblem", "flavor"));
        Assert.Empty(Subjects(typescript));
        Assert.Equal("required optional dropped", Member(dotnet, "FlavorProblem", "flavor"));
        Assert.Equal(["Kiosk.Get"], Subjects(dotnet));
    }
}
