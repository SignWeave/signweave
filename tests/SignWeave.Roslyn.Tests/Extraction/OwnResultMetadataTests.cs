using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #333: a result type of the backend's own that says its response through
/// <c>IEndpointMetadataProvider.PopulateMetadata</c>. The unambiguous form is read as the
/// annotation <c>[ProducesResponseType&lt;T&gt;(status)]</c> on the action; every other form, and
/// a member of <c>Results&lt;…&gt;</c> without the interface, gets <c>SW2027</c>.
/// </summary>
public sealed class OwnResultMetadataTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Reflection;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Http.Metadata;
        using Microsoft.AspNetCore.Mvc;
        """;

    private const string Types = """
        public interface ICode { static abstract int Value { get; } }
        public sealed class Code400 : ICode { public static int Value => 400; }
        public sealed class Code422 : ICode { public static int Value => 422; }
        public sealed class Code409 : ICode { public static int Value { get => 409; } }
        public sealed class Code410 : ICode { public static int Value { get { return 410; } } }
        public sealed class CodeAuto : ICode { public static int Value { get; } = 418; }
        public sealed class CodeComputed : ICode { public static int Value => DateTime.Now.Second > 30 ? 418 : 419; }
        public sealed record Lantern(int Id, string Name);
        public enum ShortageKind { Gone, Discontinued }
        public sealed class ShortageProblem : ProblemDetails { public required ShortageKind Shortfall { get; init; } }
        public static class Codes { public const int Teapot = 418; public static readonly int Conflict = 409; }
        public static class Helper { public static void Add(EndpointBuilder builder) { } }
        """;

    /// <summary>A result class with the given <c>PopulateMetadata</c> (a body, from <c>(</c> on), generic over <c>TCode</c> and <c>TBody</c>.</summary>
    private static string Result(string name, string populate, string interfaces = "IResult, IEndpointMetadataProvider")
        => $$"""
            public sealed class {{name}}<TCode, TBody> : {{interfaces}} where TCode : ICode
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata{{populate}}
            }
            """;

    /// <summary>The one operation of a controller with <paramref name="action"/>, and the warnings.</summary>
    /// <param name="declarations">Types of the backend.</param>
    /// <param name="action">The action, with its attributes.</param>
    /// <param name="controllerAttributes">More attributes of the controller, each after a comma.</param>
    /// <param name="library">A referenced assembly.</param>
    /// <param name="program">Statements that register the services, with <c>services</c> in scope.</param>
    /// <param name="config">The backend's <c>signweave.yaml</c>.</param>
    /// <param name="languageVersion">The C# version of the backend; C# 12 where not given.</param>
    private static (RestOperation Operation, IReadOnlyList<SignWeaveDiagnostic> Diagnostics) Extract(
        string declarations, string action, string controllerAttributes = "", MetadataReference? library = null,
        string program = "", SignWeave.Config.SignWeaveConfig? config = null, LanguageVersion languageVersion = LanguageVersion.CSharp12)
    {
        var source = $$"""
            {{Usings}}
            using Microsoft.Extensions.DependencyInjection;
            namespace Kiosk;
            {{Types}}
            {{declarations}}
            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    {{program}}
                }
            }
            [ApiController, Route("lanterns"){{controllerAttributes}}]
            public sealed class LanternsController : ControllerBase
            {
                {{action}}
            }
            """;
        var compilation = CompilationFixture.Build(source);
        if (languageVersion != LanguageVersion.CSharp12)
        {
            var tree = compilation.SyntaxTrees.Single();
            compilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(languageVersion)));
        }
        if (library is not null)
            compilation = compilation.AddReferences(library);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config),
        });
        return (result.Model.Rest.Single().Operations.Single(), result.Diagnostics);
    }

    private static string Describe(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..]
            + (named.TypeArguments.Count == 0 ? "" : "<" + string.Join(",", named.TypeArguments.Select(Describe)) + ">"),
        ListTypeRef list => "List<" + Describe(list.Element) + ">",
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.ToString()!,
    };

    /// <summary>The arms, e.g. <c>200:Lantern 422:ShortageProblem?</c>; <c>?</c> for an optional body, <c>*</c> for any success status.</summary>
    private static string Arms(RestOperation operation)
        => string.Join(" ", operation.Responses.Select(r =>
            $"{r.StatusCode}{(r.TakesAnySuccessStatus ? "*" : "")}:{string.Join("|", r.BodyTypes.Select(Describe))}{(r.IsBodyOptional ? "?" : "")}"));

    private static IEnumerable<SignWeaveDiagnostic> Own(IEnumerable<SignWeaveDiagnostic> diagnostics) => diagnostics.Where(d => d.Code == "SW2027");

    private const string Allot = "public sealed record AllotRequest(int Units);";

    [Theory]
    // The issue's form: an expression body, the status through the type parameter.
    [InlineData("(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), [\"application/problem+json\"]));")]
    // A block, with the guards the framework's own result types write.
    [InlineData("(MethodInfo method, EndpointBuilder builder) { ArgumentNullException.ThrowIfNull(method); ArgumentNullException.ThrowIfNull(builder); builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), new[] { \"application/problem+json\" })); }")]
    // Named arguments, no content types.
    [InlineData("(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(type: typeof(TBody), statusCode: TCode.Value));")]
    [InlineData("(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), null));")]
    public void The_Issue_Form_Is_Read_As_The_Annotation_Of_Its_Status(string populate)
    {
        var (operation, diagnostics) = Extract(
            Allot + Result("TypedProblem", populate),
            "[HttpPost(\"{id:int}/allot\")] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request) => TypedResults.Ok(new Lantern(id, \"\"));");
        var (annotated, _) = Extract(
            Allot + Result("TypedProblem", populate, "IResult"),
            "[HttpPost(\"{id:int}/allot\"), ProducesResponseType<ShortageProblem>(422, \"application/problem+json\")] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request) => TypedResults.Ok(new Lantern(id, \"\"));");

        Assert.Equal("200:Lantern 422:ShortageProblem", Arms(operation));
        Assert.Equal(Arms(annotated), Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Theory]
    [InlineData("Code422", 422)]
    [InlineData("Code409", 409)]   // { get => 409; }
    [InlineData("Code410", 410)]   // { get { return 410; } }
    public void A_Status_Through_A_Type_Parameter_Is_The_Constant_The_Type_Argument_Returns(string code, int status)
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));"),
            $"[HttpGet] public Results<Ok<Lantern>, TypedProblem<{code}, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal($"200:Lantern {status}:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Theory]
    [InlineData("422", "422:ShortageProblem")]
    [InlineData("StatusCodes.Status422UnprocessableEntity", "422:ShortageProblem")]
    [InlineData("Codes.Teapot", "418:ShortageProblem")]
    [InlineData("(int)System.Net.HttpStatusCode.Conflict", "409:ShortageProblem")]
    public void A_Constant_Status_Is_Read(string status, string arm)
    {
        var (operation, diagnostics) = Extract(
            $$"""
            public sealed class Shortage : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata({{status}}, typeof(ShortageProblem)));
            }
            """,
            "[HttpGet] public Results<Ok<Lantern>, Shortage> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern " + arm, Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Theory]
    [InlineData("typeof(TBody)", "ShortageProblem")]
    [InlineData("typeof(List<TBody>)", "List<ShortageProblem>")]
    [InlineData("typeof(Lantern)", "Lantern")]
    [InlineData("typeof(void)", "")]
    public void The_Body_Is_The_Type_With_The_Use_Site_Type_Arguments(string type, string body)
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", $"(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, {type}));"),
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:" + body, Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void Two_Statements_Are_Two_Arms_And_An_Explicit_Implementation_Is_Read()
    {
        var (operation, diagnostics) = Extract(
            """
            public sealed class Either : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder)
                {
                    builder.Metadata.Add(new ProducesResponseTypeMetadata(409, typeof(ProblemDetails)));
                    builder.Metadata.Add(new ProducesResponseTypeMetadata(422, typeof(ShortageProblem)));
                }
            }
            """,
            "[HttpGet] public Results<Ok<Lantern>, Either> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 409:ProblemDetails 422:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Theory]
    // A success of the backend's own: the arm replaces the placeholder, as an annotation does.
    [InlineData("public Results<TypedOk<Lantern>, NotFound> Get()", "200:Lantern 404:")]
    [InlineData("public TypedOk<Lantern> Get()", "200:Lantern")]
    [InlineData("public async Task<TypedOk<Lantern>> Get()", "200:Lantern")]
    [InlineData("public async ValueTask<Results<TypedOk<Lantern>, NotFound>> Get()", "200:Lantern 404:")]
    public void A_Success_Of_Its_Own_Is_Its_Arm(string signature, string arms)
    {
        var body = signature.Contains("async", StringComparison.Ordinal) ? "{ await Task.Yield(); return null!; }" : "=> null!;";
        var (operation, diagnostics) = Extract(
            """
            public sealed class TypedOk<TBody>(TBody body) : IResult, IEndpointMetadataProvider
            {
                public TBody Value { get; } = body;
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status200OK, typeof(TBody), ["application/json"]));
            }
            """,
            $"[HttpGet] {signature} {body}");

        Assert.Equal(arms, Arms(operation));
        Assert.DoesNotContain(diagnostics, d => d.Code is "SW2027" or "SW2006");
    }

    [Theory]
    [InlineData("public TypedProblem<Code422, ShortageProblem> Get() => null!;")]
    [InlineData("public async Task<TypedProblem<Code422, ShortageProblem>> Get() { await Task.Yield(); return null!; }")]
    [InlineData("public async ValueTask<TypedProblem<Code422, ShortageProblem>> Get() { await Task.Yield(); return null!; }")]
    [InlineData("public TypedProblemResult<Code422, ShortageProblem> Get() => null!;")]
    public void As_The_Return_Type_It_Is_The_Annotation_Of_An_Untyped_Result(string action)
    {
        // As [ProducesResponseType<ShortageProblem>(422)] on IActionResult: the placeholder stays
        // next to an error status, and SW2006 still says that nothing declares the success.
        var populate = "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), [\"application/problem+json\"]));";
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", populate) + $$"""
            public sealed class TypedProblemResult<TCode, TBody> : ActionResult, IEndpointMetadataProvider where TCode : ICode
            {
                public static void PopulateMetadata{{populate}}
            }
            """,
            "[HttpGet] " + action);

        Assert.Equal("200*:Object? 422:ShortageProblem", Arms(operation));
        Assert.Equal(["SW2006"], diagnostics.Where(d => d.Code is "SW2006" or "SW2027").Select(d => d.Code));
    }

    [Theory]
    // The framework reads the declared type only: behind IActionResult and as the T of
    // ActionResult<T> (a value there) the type says nothing, as before.
    [InlineData("public IActionResult Get() => new TypedProblemResult<Code422, ShortageProblem>();", "200*:Object?")]
    [InlineData("public ActionResult<TypedProblem<Code422, ShortageProblem>> Get() => null!;", "200:TypedProblem<TCode, TBody><Code422,ShortageProblem>")]
    public void Where_The_Framework_Does_Not_Read_It_Neither_Does_SignWeave(string action, string arms)
    {
        var populate = "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));";
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", populate) + $$"""
            public sealed class TypedProblemResult<TCode, TBody> : ActionResult, IEndpointMetadataProvider where TCode : ICode
            {
                public static void PopulateMetadata{{populate}}
            }
            """,
            "[HttpGet] " + action);

        Assert.Equal(arms, Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void The_Annotation_Of_The_Same_Response_Next_To_It_Adds_Nothing()
    {
        var populate = "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), [\"application/problem+json\"]));";
        const string Action = "[HttpPost(\"{id:int}/allot\"), ProducesResponseType<ShortageProblem>(422, \"application/problem+json\")] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request) => TypedResults.Ok(new Lantern(id, \"\"));";
        var (both, bothDiagnostics) = Extract(Allot + Result("TypedProblem", populate), Action);
        var (alone, aloneDiagnostics) = Extract(Allot + Result("TypedProblem", populate, "IResult"), Action);

        Assert.Equal(Arms(alone), Arms(both));
        Assert.Equal(alone.Responses.Single(r => r.StatusCode == 422), both.Responses.Single(r => r.StatusCode == 422), RestResponseComparer.Instance);
        // The annotation alone, on a type without the interface, is the remedy SW2027 names.
        Assert.Equal(aloneDiagnostics.Where(d => d.Code != "SW2027").Select(d => d.Text), bothDiagnostics.Select(d => d.Text));
        Assert.Single(Own(aloneDiagnostics));
    }

    [Fact]
    public void A_400_Of_Its_Own_Is_The_400_Next_To_Model_Validation()
    {
        var populate = "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), [\"application/problem+json\"]));";
        var compilation = CompilationFixture.Build($$"""
            {{Usings}}
            namespace Kiosk;
            {{Types}}
            {{Result("TypedProblem", populate)}}
            public sealed record LanternDraft(string Name);
            [ApiController, Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                [HttpPost("{id:int}/retitle")]
                public Results<Ok<Lantern>, TypedProblem<Code400, ProblemDetails>> Retitle(int id, LanternDraft wish) => TypedResults.Ok(new Lantern(id, wish.Name));
                [HttpPost("{id:int}/reshape")]
                public Results<Ok<Lantern>, TypedProblem<Code400, ShortageProblem>> Reshape(int id, LanternDraft wish) => TypedResults.Ok(new Lantern(id, wish.Name));
            }
            """);
        var operations = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = "typescript",
        }).Model.Rest.Single().Operations;

        // The ProblemDetails the action declares is one answer and model validation's
        // ValidationProblemDetails the other (#358); another type gets the validation body next to it as well.
        Assert.Equal("200:Lantern 400:ProblemDetails|ValidationProblemDetails", Arms(operations.Single(o => o.Name == "Retitle")));
        Assert.Equal("200:Lantern 400:ShortageProblem|ValidationProblemDetails", Arms(operations.Single(o => o.Name == "Reshape")));
    }

    [Fact]
    public void Under_An_Api_Convention_It_Joins_The_Convention_s_Statuses()
    {
        // ApiExplorer lists both: endpoint metadata does not switch a convention off.
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));"),
            "[HttpPost] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Post(Lantern lantern) => TypedResults.Ok(lantern);",
            controllerAttributes: ", ApiConventionType(typeof(DefaultApiConventions))");

        Assert.Equal("200:Lantern 201:Lantern 400:ProblemDetails 422:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    public static TheoryData<string, string> Unread => new()
    {
        { "(MethodInfo method, EndpointBuilder builder) { if (method is null) return; builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody))); }", "has a statement that is not read (an if)" },
        { "(MethodInfo method, EndpointBuilder builder) { var status = TCode.Value; builder.Metadata.Add(new ProducesResponseTypeMetadata(status, typeof(TBody))); }", "has a statement that is not read (a local declaration)" },
        { "(MethodInfo method, EndpointBuilder builder) { foreach (var s in new[] { 409, 422 }) builder.Metadata.Add(new ProducesResponseTypeMetadata(s, typeof(TBody))); }", "has a statement that is not read (a loop)" },
        { "(MethodInfo method, EndpointBuilder builder) => Helper.Add(builder);", "calls Helper.Add, which is not read" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(Codes.Conflict, typeof(TBody)));", "the status Codes.Conflict in builder.Metadata.Add(new ProducesResponseTypeMetadata(Codes.Conflict, typeof(TBody))) is no constant" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value));", "declares the status 422 without a type, which ApiExplorer does not list either" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeAttribute<ShortageProblem>(422));", "adds a ProducesResponseTypeAttribute, which is no response metadata of an endpoint" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeAttribute(typeof(ShortageProblem), 422));", "adds a ProducesResponseTypeAttribute, which is no response metadata of an endpoint" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)) { Description = \"x\" });", "with an object initializer, which is not read" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, Type.GetType(\"x\")));", "is no typeof of a concrete type or of a type parameter of the result type" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), [method.Name]));", "the content types in" },
        { "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new Microsoft.AspNetCore.Routing.EndpointNameMetadata(\"x\"));", "only a new ProducesResponseTypeMetadata(…) is read" },
        { "(MethodInfo method, EndpointBuilder builder) { }", "adds no response metadata" },
    };

    [Theory]
    [MemberData(nameof(Unread))]
    public void Any_Other_Form_Is_Not_Read_And_Says_Why(string populate, string reason)
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", populate),
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern", Arms(operation));
        var warning = Assert.Single(Own(diagnostics));
        Assert.Equal("Lanterns.Get", warning.Subject);
        Assert.Contains("The result type TypedProblem<Code422, ShortageProblem> is a member of Results<…>", warning.Message, StringComparison.Ordinal);
        Assert.Contains(reason, warning.Message, StringComparison.Ordinal);
        Assert.Contains("[ProducesResponseType<T>(status)]", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CodeAuto")]       // an auto-property's initializer is no constant getter
    [InlineData("CodeComputed")]   // a getter that computes
    public void A_Status_Property_That_Returns_No_Constant_Is_Not_Read(string code)
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));"),
            $"[HttpGet] public Results<Ok<Lantern>, TypedProblem<{code}, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern", Arms(operation));
        Assert.Contains("the status TCode.Value in", Assert.Single(Own(diagnostics)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Member_Of_Results_Without_The_Interface_Is_Not_Dropped_Silently()
    {
        var (operation, diagnostics) = Extract(
            Result("BareTypedProblem", "(MethodInfo method, EndpointBuilder builder) { }", "IResult"),
            "[HttpGet] public Results<Ok<Lantern>, BareTypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern", Arms(operation));
        var warning = Assert.Single(Own(diagnostics));
        Assert.Equal(
            "The result type BareTypedProblem<Code422, ShortageProblem> is a member of Results<…>, but SignWeave cannot read what it answers: "
            + "it does not implement IEndpointMetadataProvider, so nothing declares its status or its body. "
            + "Its responses are not part of the generated result type: they arrive in the catch-all arm (Unexpected in .NET). "
            + "Declare its response on the action with [ProducesResponseType<T>(status)], the type it writes and its status, "
            + "or say it in the type's PopulateMetadata as builder.Metadata.Add(new ProducesResponseTypeMetadata(status, typeof(T), contentTypes)) with a constant status.",
            warning.Message);
    }

    [Fact]
    public void An_Annotation_Does_Not_End_The_Warning_For_A_Type_Whose_Status_Is_Unknown()
    {
        var (operation, diagnostics) = Extract(
            Result("BareTypedProblem", "(MethodInfo method, EndpointBuilder builder) { }", "IResult"),
            "[HttpGet, ProducesResponseType<ShortageProblem>(422)] public Results<Ok<Lantern>, BareTypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:ShortageProblem", Arms(operation));
        Assert.Contains(
            "The operation declares 422 already; SignWeave cannot tell which status the type writes, so it cannot tell whether that covers it: once it does, accept this warning in a baseline.",
            Assert.Single(Own(diagnostics)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Some_Statements_Read_And_Some_Not_Give_The_Arms_And_The_Warning()
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) { builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody))); Helper.Add(builder); }"),
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:ShortageProblem", Arms(operation));
        Assert.Contains("SignWeave reads its status 422, but cannot read all it declares: its PopulateMetadata calls Helper.Add, which is not read", Assert.Single(Own(diagnostics)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void As_The_Return_Type_An_Unread_Provider_Warns_Next_To_SW2006()
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => Helper.Add(builder);"),
            "[HttpGet] public TypedProblem<Code422, ShortageProblem> Get() => null!;");

        Assert.Equal("200*:Object?", Arms(operation));
        Assert.Equal(["SW2006", "SW2027"], diagnostics.Where(d => d.Code is "SW2006" or "SW2027").Select(d => d.Code).Order());
        Assert.StartsWith(
            "The return type TypedProblem<Code422, ShortageProblem> declares its response through IEndpointMetadataProvider, which ApiExplorer lists, but SignWeave cannot read what it answers",
            Assert.Single(Own(diagnostics)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void As_The_Return_Type_Without_The_Interface_It_Keeps_SW2006_Alone()
    {
        var (_, diagnostics) = Extract(
            Result("BareTypedProblem", "(MethodInfo method, EndpointBuilder builder) { }", "IResult"),
            "[HttpGet] public BareTypedProblem<Code422, ShortageProblem> Get() => null!;");

        Assert.Equal(["SW2006"], diagnostics.Where(d => d.Code is "SW2006" or "SW2027").Select(d => d.Code));
    }

    [Fact]
    public void A_Provider_From_A_Referenced_Assembly_Without_Source_Is_Not_Read()
    {
        var library = CSharpCompilation.Create(
            "KioskResults",
            [CSharpSyntaxTree.ParseText(Usings + """
                namespace KioskResults;
                public sealed class Gone : IResult, IEndpointMetadataProvider
                {
                    public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                    public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(410, typeof(void)));
                }
                """, new CSharpParseOptions(LanguageVersion.CSharp12))],
            CompilationFixture.Build("").References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(library.Emit(image).Success);

        var (operation, diagnostics) = Extract(
            "",
            "[HttpGet] public Results<Ok<Lantern>, KioskResults.Gone> Get() => TypedResults.Ok(new Lantern(1, \"\"));",
            library: MetadataReference.CreateFromImage(image.ToArray()));

        Assert.Equal("200:Lantern", Arms(operation));
        Assert.Contains("its PopulateMetadata is declared in KioskResults, whose source is not read", Assert.Single(Own(diagnostics)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Body_Type_And_What_It_References_Are_Generated()
    {
        var compilation = CompilationFixture.Build($$"""
            {{Usings}}
            namespace Kiosk;
            {{Types}}
            public sealed class Shortage : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(422, typeof(ShortageProblem)));
            }
            [ApiController, Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                [HttpGet] public Results<NoContent, Shortage> Get() => TypedResults.NoContent();
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Kiosk",
            Target = "typescript",
        }).Model;

        Assert.Contains(model.Types, t => t.Id.Value == "Kiosk.ShortageProblem");
        Assert.Contains(model.Types, t => t.Id.Value == "Kiosk.ShortageKind");
    }

    [Fact]
    public void SW2027_Is_In_The_Catalog()
        => Assert.Contains(DiagnosticCatalog.All, d => d.Code == "SW2027");

    // --- Review of #333: types nested in a generic type, robustness ---

    private const string Box = "public sealed class Box<T> { public sealed record Item(T Value); }";

    /// <summary>A type reference in full: the type's id and its type arguments, an array's element.</summary>
    private static string Full(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value + (named.TypeArguments.Count == 0 ? "" : "<" + string.Join(",", named.TypeArguments.Select(Full)) + ">"),
        ArrayTypeRef array => Full(array.Element) + "[]",
        ListTypeRef list => "List<" + Full(list.Element) + ">",
        _ => Describe(type),
    };

    private static string FullArms(RestOperation operation)
        => string.Join(" ", operation.Responses.Select(r => $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(Full))}{(r.IsBodyOptional ? "?" : "")}"));

    [Theory]
    // It crashed the run: a type nested in a generic one is "generic" without type arguments of its own.
    [InlineData("typeof(Box<Lantern>.Item)", "Box<Lantern>.Item", "409:Kiosk.Box<T>.Item")]
    [InlineData("typeof(Box<Lantern>.Item[])", "Box<Lantern>.Item[]", "409:Kiosk.Box<T>.Item[]")]
    public void A_Type_Nested_In_A_Constructed_Generic_Type_Is_Read_As_Its_Annotation(string type, string annotated, string arm)
    {
        var (operation, diagnostics) = Extract(
            Box + $$"""
            public sealed class ConcreteNested : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(409, {{type}}));
            }
            """,
            "[HttpGet] public Results<Ok<Lantern>, ConcreteNested> Get() => TypedResults.Ok(new Lantern(1, \"\"));");
        var (annotation, _) = Extract(
            Box + "public sealed class ConcreteNested : IResult { public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask; }",
            $"[HttpGet, ProducesResponseType<{annotated}>(409)] public Results<Ok<Lantern>, ConcreteNested> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Kiosk.Lantern " + arm, FullArms(operation));
        Assert.Equal(FullArms(annotation), FullArms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void A_Type_Nested_In_A_Generic_Type_Over_A_Type_Parameter_Is_Substituted()
    {
        var (operation, diagnostics) = Extract(
            Box + Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(Box<TBody>.Item)));"),
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");
        var (annotation, _) = Extract(
            Box + Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) { }", "IResult"),
            "[HttpGet, ProducesResponseType<Box<ShortageProblem>.Item>(422)] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:Item", Arms(operation));
        Assert.Equal(FullArms(annotation), FullArms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Theory]
    [InlineData("typeof(TBody[])")]
    [InlineData("typeof(Box<TBody>.Item[])")]
    [InlineData("typeof(List<TBody[]>)")]
    public void An_Array_Over_A_Type_Parameter_Is_Not_Read_And_Says_So(string type)
    {
        var (operation, diagnostics) = Extract(
            Box + Result("TypedProblem", $"(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, {type}));"),
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern", Arms(operation));
        Assert.Contains($"the type {type} in builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, {type})) is an array over a type parameter, which is not read",
            Assert.Single(Own(diagnostics)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Whatever_Makes_The_Reading_Fail_Is_A_Reason_Not_A_Failed_Run()
    {
        var compilation = CompilationFixture.Build("public sealed class Gone { }");
        var type = compilation.GetTypeByMetadataName("Gone")!;

        var reading = OwnResultMetadata.Guarded(type, inResults: true, () => throw new InvalidOperationException("Cannot create constructed generic type from non-generic type."));

        Assert.Empty(reading.Annotations);
        Assert.Equal(["reading its PopulateMetadata failed (InvalidOperationException: Cannot create constructed generic type from non-generic type.)"], reading.Unread);
        Assert.False(reading.InSource);
    }

    // --- Review of #333: where the implementation is ---

    [Theory]
    // The implementation in a generic base class, with the base's type arguments.
    [InlineData("public sealed class DerivedShortage : ProblemBase<Code422, ShortageProblem>;", "DerivedShortage")]
    // A derived generic type that passes its type argument on to the base.
    [InlineData("public sealed class Passing<TBody> : ProblemBase<Code422, TBody>;", "Passing<ShortageProblem>")]
    public void An_Implementation_In_A_Base_Class_Is_Read_With_The_Base_s_Type_Arguments(string derived, string member)
    {
        var (operation, diagnostics) = Extract(
            """
            public abstract class ProblemBase<TCode, TBody> : IResult, IEndpointMetadataProvider where TCode : ICode
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                    builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
            }
            """ + derived,
            $"[HttpGet] public Results<Ok<Lantern>, {member}> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void A_Partial_Method_Is_Read_From_Its_Implementing_Part()
    {
        var (operation, diagnostics) = Extract(
            """
            public sealed partial class PartialShortage : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static partial void PopulateMetadata(MethodInfo method, EndpointBuilder builder);
            }
            public sealed partial class PartialShortage
            {
                public static partial void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                    builder.Metadata.Add(new ProducesResponseTypeMetadata(422, typeof(ShortageProblem)));
            }
            """,
            "[HttpGet] public Results<Ok<Lantern>, PartialShortage> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal("200:Lantern 422:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void A_Partial_Status_Property_Is_Read_From_Its_Implementing_Part()
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));") + """
            public sealed partial class Code423 : ICode { public static partial int Value { get; } }
            public sealed partial class Code423 { public static partial int Value { get => 423; } }
            """,
            "[HttpGet] public Results<Ok<Lantern>, TypedProblem<Code423, ShortageProblem>> Get() => TypedResults.Ok(new Lantern(1, \"\"));",
            languageVersion: LanguageVersion.CSharp14);

        Assert.Equal("200:Lantern 423:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void A_Static_Property_Of_The_Type_Itself_Is_Read()
    {
        var (operation, diagnostics) = Extract(
            """
            public sealed class OwnStatus : IResult, IEndpointMetadataProvider
            {
                public static int Status => 409;
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(Status, typeof(Lantern)));
            }
            """,
            "[HttpGet] public Results<NoContent, OwnStatus> Get() => TypedResults.NoContent();");

        Assert.Equal("204: 409:Lantern", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    // --- Review of #333: a type whose source the backend cannot change ---

    [Fact]
    public void A_Framework_Type_In_Results_Is_Offered_The_Annotation_Only()
    {
        var (_, diagnostics) = Extract(
            "",
            "[HttpGet] public Results<Ok<Lantern>, SignOutResult> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal(
            "The result type SignOutResult is a member of Results<…>, but SignWeave cannot read what it answers: "
            + "it does not implement IEndpointMetadataProvider, so nothing declares its status or its body. "
            + "Its responses are not part of the generated result type: they arrive in the catch-all arm (Unexpected in .NET). "
            + "Declare its response on the action with [ProducesResponseType<T>(status)], the type it writes and its status.",
            Assert.Single(Own(diagnostics)).Message);
    }

    // --- Review of #333: nested Results<…> ---

    [Theory]
    [InlineData("Results<Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>, NotFound>")]
    [InlineData("Results<NotFound, Results<Ok<Lantern>, Results<TypedProblem<Code422, ShortageProblem>, NoContent>>>")]
    [InlineData("Task<Results<Results<Ok<Lantern>, NotFound>, TypedProblem<Code422, ShortageProblem>>>")]
    public void A_Nested_Results_Is_Read_As_Its_Members(string returnType)
    {
        var (operation, diagnostics) = Extract(
            Result("TypedProblem", "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));"),
            $"[HttpGet] public {returnType} Get() => throw new NotSupportedException();");

        Assert.Equal(returnType.Contains("NoContent", StringComparison.Ordinal) ? "200:Lantern 204: 404: 422:ShortageProblem" : "200:Lantern 404: 422:ShortageProblem", Arms(operation));
        Assert.Empty(Own(diagnostics));
    }

    [Fact]
    public void A_Member_Of_A_Nested_Results_That_Cannot_Be_Read_Is_Warned_About()
    {
        var (operation, diagnostics) = Extract(
            Result("BareTypedProblem", "(MethodInfo method, EndpointBuilder builder) { }", "IResult"),
            "[HttpGet] public Results<Results<Ok<Lantern>, BareTypedProblem<Code422, ShortageProblem>>, NotFound> Get() => throw new NotSupportedException();");

        Assert.Equal("200:Lantern 404:", Arms(operation));
        Assert.StartsWith("The result type BareTypedProblem<Code422, ShortageProblem> is a member of Results<…>", Assert.Single(Own(diagnostics)).Message, StringComparison.Ordinal);
    }

    // --- Review of #333: what the type declares adds to the arms, never takes one away ---

    public static TheoryData<string, string, string, string, string, string> Interplay => new()
    {
        // name, controller attributes, action attributes, program, global config types, expected arms with the metadata
        { "controller annotation", ", ProducesResponseType<Refusal>(422)", "", "", "", "200:Lantern 422:Refusal|ShortageProblem" },
        { "action annotation", "", ", ProducesResponseType<Refusal>(422)", "", "", "200:Lantern 422:Refusal|ShortageProblem" },
        { "untyped action annotation", "", ", ProducesResponseType(422)", "", "", "200:Lantern 422:ProblemDetails|ShortageProblem" },
        { "global filter", "", "", "services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(Refusal), 422)));", "", "200:Lantern 422:ShortageProblem|Refusal" },
        { "responses.global", "", "", "", "Kiosk.Refusal", "200:Lantern 422:ShortageProblem|Refusal" },
        { "API convention", ", ApiConventionType(typeof(DefaultApiConventions))", "", "", "", "200:Lantern 201:Lantern 400:ProblemDetails 422:ShortageProblem" },
        { "default response type", "", ", ProducesDefaultResponseType", "", "", "200:Lantern 422:ShortageProblem" },
    };

    [Theory]
    [MemberData(nameof(Interplay))]
    public void What_The_Type_Declares_Adds_To_The_Arms_Without_It(string name, string controllerAttributes, string actionAttributes, string program, string global, string expected)
    {
        _ = name;
        var populate = "(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody)));";
        var config = global.Length == 0 ? null : new SignWeave.Config.SignWeaveConfig
        {
            Responses = new SignWeave.Config.ResponsesConfig { Global = [new SignWeave.Config.GlobalResponseConfig { Type = global, Statuses = [422] }] },
        };
        const string Refusal = "public sealed record Refusal(string Reason);";
        string Action(string type) => $"[HttpPost{actionAttributes}] public Results<Ok<Lantern>, {type}<Code422, ShortageProblem>> Post(Lantern lantern) => TypedResults.Ok(lantern);";

        var (with, _) = Extract(Refusal + Result("TypedProblem", populate), Action("TypedProblem"), controllerAttributes, program: program, config: config);
        var (without, _) = Extract(Refusal + Result("BareTypedProblem", populate, "IResult"), Action("BareTypedProblem"), controllerAttributes, program: program, config: config);

        Assert.Equal(expected, Arms(with));
        // Every arm and every body the operation has without the metadata, it has with it.
        foreach (var arm in without.Responses)
        {
            var same = with.Responses.SingleOrDefault(r => r.StatusCode == arm.StatusCode);
            Assert.True(same is not null, $"{name}: the arm {arm.StatusCode} is gone");
            Assert.True(arm.BodyTypes.Select(Describe).All(b => same.BodyTypes.Select(Describe).Contains(b)), $"{name}: a body of {arm.StatusCode} is gone");
            Assert.True(!arm.TakesAnySuccessStatus || same.TakesAnySuccessStatus, $"{name}: {arm.StatusCode} takes no more any success status");
        }
    }

    // --- Review of #333: a status outside 100–599 ---

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public void A_Status_Outside_The_Range_Is_The_Same_Arm_As_The_Annotation_Gives(int status)
    {
        var populate = $"(MethodInfo method, EndpointBuilder builder) => builder.Metadata.Add(new ProducesResponseTypeMetadata({status}, typeof(ShortageProblem)));";
        var (read, _) = Extract(
            $$"""
            public sealed class Odd : IResult, IEndpointMetadataProvider
            {
                public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
                public static void PopulateMetadata{{populate}}
            }
            """,
            "[HttpGet] public Results<Ok<Lantern>, Odd> Get() => TypedResults.Ok(new Lantern(1, \"\"));");
        var (annotated, _) = Extract(
            "public sealed class Odd : IResult { public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask; }",
            $"[HttpGet, ProducesResponseType<ShortageProblem>({status})] public Results<Ok<Lantern>, Odd> Get() => TypedResults.Ok(new Lantern(1, \"\"));");

        Assert.Equal(Arms(annotated), Arms(read));
        Assert.Contains($" {status}:ShortageProblem", " " + Arms(read), StringComparison.Ordinal);
    }

    private sealed class RestResponseComparer : IEqualityComparer<RestResponse>
    {
        public static readonly RestResponseComparer Instance = new();

        public bool Equals(RestResponse? x, RestResponse? y)
            => x is not null && y is not null && x.StatusCode == y.StatusCode && x.IsBodyOptional == y.IsBodyOptional
               && x.IsBodyNullable == y.IsBodyNullable && x.ContentType == y.ContentType
               && x.BodyTypes.Select(Describe).SequenceEqual(y.BodyTypes.Select(Describe));

        public int GetHashCode(RestResponse obj) => obj.StatusCode;
    }
}
