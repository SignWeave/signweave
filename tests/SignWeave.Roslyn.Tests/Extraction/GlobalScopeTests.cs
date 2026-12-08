using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #358: an entry of <c>responses.global</c> with <c>scope: answered</c> gives its arm only to an
/// operation that has an arm for the status already, from anything but a global entry. Where it
/// applies, the arm is what an entry without the key gives; where it does not, the operation is
/// what it is without the entry.
/// </summary>
public sealed class GlobalScopeTests
{
    private const string Actions = """
        // Model validation's 400.
        [HttpPost] public Created<Signal> Create(SignalDraft draft) => default!;
        // Nothing that answers 400.
        [HttpGet("{id:int}")] public Ok<Signal> Get(int id) => default!;
        [HttpDelete("{id:int}")] public NoContent Remove(int id) => default!;
        // A 400 of the action's own without a body, and one with a body of its own.
        [HttpPost("{id:int}/lock")] public Results<Ok<Signal>, BadRequest> Lock(int id) => default!;
        [HttpPost("{id:int}/seal"), ProducesResponseType<Denial>(400)] public ActionResult<Signal> Seal(int id) => default!;
        // A 404 of the action's own.
        [HttpGet("{id:int}/beacon")] public Results<Ok<Signal>, NotFound> Beacon(int id) => default!;
        // 401 and 403 that authorization derives.
        [HttpPut("{id:int}/vault"), Authorize(Policy = "keeper")] public Ok<Signal> Vault(int id) => default!;
        """;

    private static string Global(string scope, string type = "Microsoft.AspNetCore.Mvc.ProblemDetails", string statuses = "400")
        => $"responses:\n  global:\n    - type: {type}\n      statuses: [{statuses}]\n" + (scope.Length == 0 ? "" : $"      scope: {scope}\n");

    private static ExtractionResult Extract(string? yaml, string actions = Actions, string target = "typescript")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Kiosk;

            public sealed record Signal(int Id, string Name);
            public sealed record SignalDraft(string Name);
            public sealed record Denial(string Reason);
            public sealed record Fault(string Code);

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers();
            }

            [ApiController, Route("signals")]
            public sealed class SignalsController : ControllerBase
            {
                {{actions}}
            }

            [ApiController, Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                [HttpGet] public Ok<Signal[]> List() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = target,
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static RestOperation Operation(ExtractionResult result, string name)
        => result.Model.Rest.SelectMany(r => r.Operations).Single(o => o.Name == name);

    /// <summary>The arm of a status, e.g. <c>ProblemDetails|ValidationProblemDetails?</c>; <c>-</c> where the operation has none.</summary>
    private static string Arm(ExtractionResult result, string operation, int status = 400)
        => Operation(result, operation).Responses.SingleOrDefault(r => r.StatusCode == status) is { } arm
            ? string.Join("|", arm.BodyTypes.Select(Name)) + (arm.IsBodyOptional ? "?" : "")
              + (arm.Forms is null ? "" : " by " + string.Join(", ", arm.Forms.Select(f => Name(f.Type))))
            : "-";

    private static string Name(TypeRef type) => type is NamedTypeRef named ? named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..] : type.ToString()!;

    /// <summary>Everything a generator reads of an operation's responses.</summary>
    private static string Responses(RestOperation operation)
        => string.Join("; ", operation.Responses.Select(r =>
            $"{r.StatusCode} {string.Join("|", r.BodyTypes.Select(b => b.ToString()))} optional={r.IsBodyOptional} nullable={r.IsBodyNullable} {r.ContentType} "
            + (r.Forms is null ? "" : string.Join(",", r.Forms.Select(f => $"{f.Type}:{f.Test}")))));

    public static TheoryData<string, string, string> Arms => new()
    {
        // Model validation's 400: the pair, as for an entry without the key.
        { "Create", "ProblemDetails|ValidationProblemDetails", "ProblemDetails|ValidationProblemDetails" },
        // Nothing answers 400: no arm, where every operation had one.
        { "Get", "-", "ProblemDetails" },
        { "Remove", "-", "ProblemDetails" },
        { "List", "-", "ProblemDetails" },
        // A 400 of the action's own, without a body and with one: joined, as without the key.
        { "Lock", "ProblemDetails?", "ProblemDetails?" },
        { "Seal", "Denial|ProblemDetails", "Denial|ProblemDetails" },
    };

    [Theory]
    [MemberData(nameof(Arms))]
    public void Only_An_Operation_That_Answers_The_Status_Gets_The_Arm(string operation, string answered, string all)
    {
        Assert.Equal(answered, Arm(Extract(Global("answered")), operation));
        Assert.Equal(all, Arm(Extract(Global("all")), operation));
        Assert.Equal(all, Arm(Extract(Global("")), operation));
    }

    [Fact]
    public void Where_It_Applies_The_Operation_Is_What_An_Entry_Without_The_Key_Gives_And_Elsewhere_What_No_Entry_Gives()
    {
        var answered = Extract(Global("answered"));
        var all = Extract(Global(""));
        var none = Extract(null);

        foreach (var operation in (string[])["Create", "Lock", "Seal"])
            Assert.Equal(Responses(Operation(all, operation)), Responses(Operation(answered, operation)));
        foreach (var operation in (string[])["Get", "Remove", "Beacon", "Vault", "List"])
            Assert.Equal(Responses(Operation(none, operation)), Responses(Operation(answered, operation)));
    }

    [Fact]
    public void The_Pair_Is_Split_By_The_Discriminator_Where_The_Entry_Applies()
    {
        var result = Extract(Global("answered") + "  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: [validation]\n");

        Assert.Equal("ProblemDetails|ValidationProblemDetails by ValidationProblemDetails, ProblemDetails", Arm(result, "Create"));
        Assert.Equal("-", Arm(result, "Get"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2038" or "SW5002");
    }

    [Fact]
    public void Without_The_Discriminator_SW2038_Counts_Only_The_Operations_That_Have_The_Pair()
    {
        var warning = Assert.Single(Extract(Global("answered")).Diagnostics, d => d.Code == "SW2038");

        Assert.Contains("1 operation answers", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Signals.Create (400)", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Entry_With_Several_Statuses_Is_Applied_Status_By_Status()
    {
        var result = Extract(Global("answered", type: "Kiosk.Fault", statuses: "400, 404, 401, 403"));

        Assert.Equal("Fault?", Arm(result, "Beacon", 404));
        Assert.Equal("-", Arm(result, "Beacon", 400));
        Assert.Equal("-", Arm(result, "Get", 404));
        Assert.Equal("Fault", Arm(result, "Vault", 401));
        Assert.Equal("Fault", Arm(result, "Vault", 403));
        Assert.Equal("-", Arm(result, "Vault", 400));
        // Told apart by the members, as without the key.
        Assert.Equal(Arm(Extract(Global("", type: "Kiosk.Fault", statuses: "400, 404, 401, 403")), "Create"), Arm(result, "Create"));
        Assert.StartsWith("Fault|ValidationProblemDetails by ", Arm(result, "Create"), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW5002");
    }

    [Fact]
    public void Scoped_Entries_Do_Not_Reach_Each_Other_And_Their_Order_Changes_Nothing()
    {
        const string Fault = "    - type: Kiosk.Fault\n      statuses: [404]\n      scope: answered\n";
        const string Problem = "    - type: Microsoft.AspNetCore.Mvc.ProblemDetails\n      statuses: [400]\n      scope: answered\n";
        const string Server = "    - type: Kiosk.Fault\n      statuses: [500]\n";
        var first = Extract("responses:\n  global:\n" + Fault + Problem);
        var second = Extract("responses:\n  global:\n" + Problem + Fault);
        // An entry without the key adds its arm everywhere; it does not open a status for the others.
        var third = Extract("responses:\n  global:\n" + Server.Replace("Kiosk.Fault", "Kiosk.Denial", StringComparison.Ordinal) + Problem + Fault);

        foreach (var operation in (string[])["Create", "Get", "Remove", "Lock", "Seal", "Beacon", "Vault", "List"])
        {
            Assert.Equal(Responses(Operation(first, operation)), Responses(Operation(second, operation)));
            Assert.Equal("Denial", Arm(third, operation, 500));
        }
        Assert.Equal("-", Arm(first, "Get", 404));
        Assert.Equal("-", Arm(first, "Get", 400));
        Assert.Equal("-", Arm(third, "Get", 400));
    }

    [Fact]
    public void A_Type_Of_An_Entry_That_Applies_Nowhere_Is_Not_Generated()
    {
        var result = Extract(Global("answered", type: "Kiosk.Fault", statuses: "409"));

        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Kiosk.Fault");
        Assert.Contains(Extract(Global("", type: "Kiosk.Fault", statuses: "409")).Model.Types, t => t.Id.Value == "Kiosk.Fault");
    }

    [Fact]
    public void An_Entry_That_Reaches_No_Operation_For_A_Status_Is_Reported_Once_With_Those_Statuses()
    {
        var warning = Assert.Single(Extract(Global("answered", type: "Kiosk.Fault", statuses: "400, 409, 500")).Diagnostics, d => d.Code == "SW5002");

        Assert.Equal("responses.global[0]", warning.Subject);
        Assert.Contains("has no effect for statuses 409 and 500: with scope: answered", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Extract(Global("", type: "Kiosk.Fault", statuses: "409")).Diagnostics, d => d.Code == "SW5002");
    }

    [Fact]
    public void An_Operation_A_Target_Leaves_Out_Does_Not_Count()
    {
        // The only controller with an operation that answers 404 is left out of the target.
        var yaml = Global("answered", type: "Kiosk.Fault", statuses: "404")
            + "targets:\n  - name: typescript\n    exclude: [\"Kiosk.SignalsController\"]\n";

        var warning = Assert.Single(Extract(yaml).Diagnostics, d => d.Code == "SW5002");

        Assert.Equal("responses.global[0]", warning.Subject);
        Assert.Contains("status 404", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Extract(Global("answered", type: "Kiosk.Fault", statuses: "404")).Diagnostics, d => d.Code == "SW5002");
    }

    public static TheoryData<string, string, bool> Written => new()
    {
        // ── Read: the status counts, and the arm is the unscoped entry's ──
        { "BadRequest()", "[HttpGet(\"legacy\")] public ActionResult<Signal> Legacy(bool fail) { if (fail) return BadRequest(); return new Signal(1, \"Lantern\"); }", true },
        { "BadRequest(value)", "[HttpGet(\"legacy\")] public IActionResult Legacy() => BadRequest(\"no\");", true },
        { "StatusCode(400)", "[HttpGet(\"legacy\")] public IActionResult Legacy(bool fail) => fail ? StatusCode(400) : Ok();", true },
        { "StatusCode(400, value)", "[HttpGet(\"legacy\")] public IActionResult Legacy() => StatusCode(StatusCodes.Status400BadRequest, \"no\");", true },
        { "Problem(statusCode: 400)", "[HttpGet(\"legacy\")] public IActionResult Legacy() => Problem(\"no\", statusCode: 400);", true },
        { "new BadRequestResult()", "[HttpGet(\"legacy\")] public IActionResult Legacy() => new BadRequestResult();", true },
        { "new BadRequestObjectResult(value)", "[HttpGet(\"legacy\")] public IActionResult Legacy() => new BadRequestObjectResult(\"no\");", true },
        { "new StatusCodeResult(400)", "[HttpGet(\"legacy\")] public IActionResult Legacy() => new StatusCodeResult(400);", true },
        { "Results.BadRequest()", "[HttpGet(\"legacy\")] public IResult Legacy() => Results.BadRequest();", true },
        { "Results.ValidationProblem", "[HttpGet(\"legacy\")] public IResult Legacy() => Results.ValidationProblem(new System.Collections.Generic.Dictionary<string, string[]>());", true },
        { "Results.Problem(statusCode: 400)", "[HttpGet(\"legacy\")] public IResult Legacy() => Results.Problem(statusCode: 400);", true },
        { "TypedResults.BadRequest() in an IResult", "[HttpGet(\"legacy\")] public async System.Threading.Tasks.Task<IResult> Legacy(bool fail) { await System.Threading.Tasks.Task.Yield(); return fail ? TypedResults.BadRequest() : TypedResults.Ok(); }", true },
        { "a switch expression", "[HttpGet(\"legacy\")] public IActionResult Legacy(int mode) => mode switch { 0 => Ok(), _ => BadRequest() };", true },
        // ── Not read: the status does not count ──
        { "a helper method", "[HttpGet(\"legacy\")] public IActionResult Legacy() => Refuse(); private IActionResult Refuse() => BadRequest();", false },
        { "a status that is no constant", "[HttpGet(\"legacy\")] public IActionResult Legacy(int status) => StatusCode(status);", false },
        { "Problem() without a status", "[HttpGet(\"legacy\")] public IActionResult Legacy() => Problem(\"no\");", false },
        { "a local function", "[HttpGet(\"legacy\")] public IActionResult Legacy() { IActionResult Refuse() => BadRequest(); return Refuse(); }", false },
        { "a variable", "[HttpGet(\"legacy\")] public IActionResult Legacy() { IActionResult refused = BadRequest(); return refused; }", false },
        { "ValidationProblem() of ControllerBase", "[HttpGet(\"legacy\")] public IActionResult Legacy() => ValidationProblem();", false },
        { "another status", "[HttpGet(\"legacy\")] public IActionResult Legacy() => NotFound();", false },
    };

    [Theory]
    [MemberData(nameof(Written))]
    public void A_Status_The_Actions_Code_Visibly_Writes_Counts(string form, string action, bool counts)
    {
        var answered = Extract(Global("answered"), action);
        var all = Extract(Global(""), action);
        var none = Extract(null, action);

        Assert.True(counts ? Arm(answered, "Legacy") != "-" : Arm(answered, "Legacy") == "-", form);
        Assert.Equal(Responses(Operation(counts ? all : none, "Legacy")), Responses(Operation(answered, "Legacy")));
    }

    [Theory]
    [InlineData("NotFound()", "404")]
    [InlineData("new NotFoundObjectResult(\"no\")", "404")]
    [InlineData("Conflict()", "409")]
    [InlineData("UnprocessableEntity(\"no\")", "422")]
    [InlineData("StatusCode(503)", "503")]
    public void Every_Error_Status_That_Is_Written_Counts_For_Its_Status(string call, string status)
    {
        var action = $"[HttpGet(\"legacy\")] public IActionResult Legacy() => {call};";

        var answered = Extract(Global("answered", type: "Kiosk.Fault", statuses: status), action);

        Assert.Equal(
            Responses(Operation(Extract(Global("", type: "Kiosk.Fault", statuses: status), action), "Legacy")),
            Responses(Operation(answered, "Legacy")));
        Assert.Contains("Fault", Arm(answered, "Legacy", int.Parse(status, System.Globalization.CultureInfo.InvariantCulture)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_401_Or_403_Of_An_Anonymous_Action_Takes_No_Global_Body_And_The_Entry_Is_Reported()
    {
        // A global 401 or 403 only types the arm authorization derives (ADR 0032, section 3).
        const string Actions = """
            [HttpGet("open")] public Results<Ok<Signal>, UnauthorizedHttpResult, ForbidHttpResult> Open() => default!;
            """;

        var result = Extract(Global("answered", type: "Kiosk.Denial", statuses: "401, 403"), Actions);

        Assert.Equal(Responses(Operation(Extract(null, Actions), "Open")), Responses(Operation(result, "Open")));
        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Kiosk.Denial");
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW5002");
        Assert.Contains("has no effect for statuses 401 and 403", warning.Message, StringComparison.Ordinal);
    }
}
