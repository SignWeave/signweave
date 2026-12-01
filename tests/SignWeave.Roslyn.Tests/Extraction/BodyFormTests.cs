using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #269, ADR 0038: whether a client can tell the bodies of one arm apart, by which evidence, and
/// <c>SW2004</c> where it cannot. What the framework writes as problem JSON is pinned by
/// <c>ProblemContentTypeTests</c> in the .NET generator's tests.
/// </summary>
public sealed class BodyFormTests
{
    private const string Types = """
        public sealed record ErrorInfo(string Code, string Message);
        public sealed record Other(string Reason);
        public sealed record Loose(string? Note);
        public sealed record Vague(string? Hint);
        public sealed class Open
        {
            public string? Note { get; set; }
            [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
        }
        public enum Severity { Low = 1, High = 2 }
        public enum Phase { Start = 10, End = 11 }
        public sealed record Alert(Severity Level, string? Text);
        public sealed record Step(Phase Level, string? Name);
        public sealed class OutOfStock : ProblemDetails { public int Left { get; set; } }
        public record Unsealed(string Why);
        public record LooseEnd(string Tag);
        public record Parent(string Kin);
        public sealed record Child(string Kin, string Toy) : Parent(Kin);
        public record Mother(string Care);
        public sealed record Son(string Care, string Kin) : Mother(Care);
        public sealed record Counted([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Count);
        public class OpenBase { [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; } }
        public sealed class Extended : OpenBase { public string? Note { get; set; } }
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Mood { Calm, Angry }
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Weather { Sunny, Rainy }
        public sealed record Feeling(Mood Mood);
        public sealed record Forecast(Weather Mood);
        public sealed record Shout([property: JsonPropertyName("CODE")] string Value);
        public sealed record Quiet([property: JsonPropertyName("code")] string Value);
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
                => services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(404)));
        }
        """;

    private const string Actions = """
        [HttpGet("kind")] public Results<Ok<int>, BadRequest<string>, BadRequest<ErrorInfo>> Kind() => default!;
        [HttpGet("values")] public Results<Ok<int>, BadRequest<Alert>, BadRequest<Step>> Values() => default!;
        [HttpGet("member")] public Results<Ok<int>, BadRequest<ErrorInfo>, BadRequest<Other>> Member() => default!;
        [HttpGet("default")] public Results<Ok<int>, BadRequest<ErrorInfo>, BadRequest<Loose>> Default() => default!;
        [HttpGet("problem"), ProducesResponseType<int>(200), ProducesResponseType(404), ProducesResponseType<ErrorInfo>(404)] public IActionResult Problem() => default!;
        [HttpGet("optional-only")] public Results<Ok<int>, BadRequest<Loose>, BadRequest<Vague>> OptionalOnly() => default!;
        [HttpGet("open")] public Results<Ok<int>, BadRequest<Open>, BadRequest<Other>> Opened() => default!;
        [HttpPost("derived")] public Results<Ok<int>, BadRequest<OutOfStock>> Derived(Other body) => default!;
        [HttpGet("success")] public Results<Ok<ErrorInfo>, Ok<Other>, NotFound> Success() => default!;
        [HttpGet("same")] public Results<Ok<int>, BadRequest<string>, BadRequest<Guid>> Same() => default!;
        [HttpGet("one-unsealed")] public Results<Ok<int>, BadRequest<Unsealed>, BadRequest<Other>> OneUnsealed() => default!;
        [HttpGet("two-unsealed")] public Results<Ok<int>, BadRequest<Unsealed>, BadRequest<LooseEnd>> TwoUnsealed() => default!;
        [HttpGet("two-derived")] public Results<Ok<int>, BadRequest<Parent>, BadRequest<Mother>> TwoDerived() => default!;
        [HttpGet("one-derived")] public Results<Ok<int>, BadRequest<Parent>, BadRequest<Unsealed>> OneDerived() => default!;
        [HttpGet("ignored")] public Results<Ok<int>, BadRequest<Counted>, BadRequest<Other>> Ignored() => default!;
        [HttpGet("dictionary")] public Results<Ok<int>, BadRequest<Dictionary<string, int>>, BadRequest<Other>> Dictionary() => default!;
        [HttpGet("inherited")] public Results<Ok<int>, BadRequest<Extended>, BadRequest<Other>> Inherited() => default!;
        [HttpGet("text-enum")] public Results<Ok<int>, BadRequest<string>, BadRequest<Mood>> TextEnum() => default!;
        [HttpGet("number-enum")] public Results<Ok<int>, BadRequest<int>, BadRequest<Severity>> NumberEnum() => default!;
        [HttpGet("bytes")] public Results<Ok<int>, BadRequest<byte[]>, BadRequest<string>> Bytes() => default!;
        [HttpGet("nullable")] public Results<Ok<ErrorInfo?>, Ok<Other?>, NotFound> Nullable() => default!;
        [HttpGet("file")] public Results<FileContentHttpResult, Ok<ErrorInfo>, NotFound> File() => default!;
        [HttpGet("case")] public Results<Ok<int>, BadRequest<Shout>, BadRequest<Quiet>> Case() => default!;
        [HttpGet("names")] public Results<Ok<int>, BadRequest<Feeling>, BadRequest<Forecast>> Names() => default!;
        [HttpGet("lists")] public Results<Ok<int>, BadRequest<List<int>>, BadRequest<int[]>> Lists() => default!;
        """;

    private static readonly Lazy<ExtractionResult> Result = new(() =>
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            namespace Test;
            {{Types}}
            [ApiController, Route("items")] public class ItemsController : ControllerBase
            {
                {{Actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    });

    /// <summary>The forms of an arm as <c>Type:test</c>, in the order a client tests them; null where there are none.</summary>
    private static string? Forms(string operation, int status)
    {
        var arm = Result.Value.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses.Single(r => r.StatusCode == status);
        return arm.Forms is null ? null : string.Join(", ", arm.Forms.Select(f => Name(f.Type) + ":" + f.Test switch
        {
            null => "default",
            JsonKindTest kinds => "kind " + kinds.Kinds,
            MemberTest member => "member " + member.Member,
            MemberValuesTest values => $"values {values.Member} [{string.Join(",", values.Strings.Concat(values.Numbers.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))))}]",
            ProblemContentTypeTest => "problem",
            _ => "?",
        }));
    }

    private static string Name(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..],
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => type.ToString()!,
    };

    private static string[] Warned() => Result.Value.Diagnostics.Where(d => d.Code == "SW2004").Select(d => d.Subject).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void The_Json_Kind_Comes_First_And_The_Last_Form_Has_A_Member_Of_Its_Own()
        => Assert.Equal("String:kind String, ErrorInfo:member code", Forms("Kind", 400));

    [Fact]
    public void An_Enum_Member_With_Values_Of_Its_Own_Separates()
        // Every form is tested by its values: a member both have is no test of the last one,
        // and a value in no set (0, the default of either enum) is none of them.
        => Assert.Equal("Alert:values level [1,2], Step:values level [10,11]", Forms("Values", 400));

    [Fact]
    public void A_Member_One_Form_Always_Writes_Separates_It_From_A_Closed_Form()
        => Assert.Equal("ErrorInfo:member code, Other:member reason", Forms("Member", 400));

    [Fact]
    public void An_Object_Without_A_Member_It_Always_Writes_Is_The_Default_Form()
        => Assert.Equal("ErrorInfo:member code, Loose:default", Forms("Default", 400));

    [Fact]
    public void The_ProblemDetails_The_Framework_Writes_Is_Told_By_Its_Content_Type()
        // [ProducesResponseType(404)] without a type is the ProblemDetails MVC writes (ADR 0019).
        => Assert.Equal("ProblemDetails:problem, ErrorInfo:member code", Forms("Problem", 404));

    [Fact]
    public void Success_Bodies_Are_Told_Apart_In_A_Result()
        => Assert.Equal("ErrorInfo:member code, Other:member reason", Forms("Success", 200));

    [Fact]
    public void What_Cannot_Be_Told_Apart_Is_Reported()
    {
        // Two objects with optional members only; an open object against one whose only member
        // it may have as well; a ProblemDetails of the backend's own next to the validation
        // problem (both problem JSON, both open); and two kinds of text.
        Assert.Null(Forms("OptionalOnly", 400));
        Assert.Null(Forms("Opened", 400));
        Assert.Null(Forms("Derived", 400));
        Assert.Null(Forms("Same", 400));
        // Two types with derived types: the server writes the run-time type of a body, so a
        // derived instance of either may have the other's member (a Son has a kin).
        Assert.Null(Forms("TwoDerived", 400));
        // A member WhenWritingDefault leaves out is not always written: Counted has none, and is
        // the default form (below); a dictionary and inherited extension data may have any member.
        Assert.Null(Forms("Dictionary", 400));
        Assert.Null(Forms("Inherited", 400));
        // A text and an enum written as names, a number and one written as numbers, Base64 and
        // a text, a list and an array: one JSON kind, nothing else to test.
        Assert.Null(Forms("TextEnum", 400));
        Assert.Null(Forms("NumberEnum", 400));
        Assert.Null(Forms("Bytes", 400));
        Assert.Null(Forms("Lists", 400));
        // Member names are compared whatever their case.
        Assert.Null(Forms("Case", 400));
        // A file among the bodies is not split.
        Assert.Null(Forms("File", 200));
        Assert.Equal(
            ["Items.Bytes", "Items.Case", "Items.Derived", "Items.Dictionary", "Items.File", "Items.Inherited", "Items.Lists",
             "Items.NumberEnum", "Items.Opened", "Items.OptionalOnly", "Items.Same", "Items.TextEnum", "Items.TwoDerived"],
            Warned());

        // The forms by the names the client gives their types.
        string Message(string subject) => Result.Value.Diagnostics.Single(d => d.Code == "SW2004" && d.Subject == subject).Message;
        Assert.StartsWith("status 400 declares different bodies (Loose, Vague) that a client cannot tell apart", Message("Items.OptionalOnly"), StringComparison.Ordinal);
        Assert.StartsWith("status 400 declares different bodies (List<int>, int[]) that a client cannot tell apart", Message("Items.Lists"), StringComparison.Ordinal);
        Assert.StartsWith("status 400 declares different bodies (byte[], string) that a client cannot tell apart", Message("Items.Bytes"), StringComparison.Ordinal);
        Assert.StartsWith("status 400 declares different bodies (Dictionary<string, int>, Other) that a client cannot tell apart", Message("Items.Dictionary"), StringComparison.Ordinal);
        Assert.EndsWith(
            "Parent has the derived type Child, which may carry any member. Mother has the derived type Son, which may carry any member.",
            Message("Items.TwoDerived"), StringComparison.Ordinal);
    }

    [Fact]
    public void One_Type_That_Is_Not_Sealed_Is_Told_Apart_From_A_Sealed_One()
        // Other is sealed, so no body of it has why; Unsealed always writes it.
        => Assert.Equal("Unsealed:member why, Other:member reason", Forms("OneUnsealed", 400));

    [Fact]
    public void Two_Types_That_Are_Not_Sealed_Without_Derived_Types_Are_Told_Apart()
        // ADR 0038, addendum: no type of the source derives from either, so no body of one has the other's member.
        => Assert.Equal("Unsealed:member why, LooseEnd:member tag", Forms("TwoUnsealed", 400));

    [Fact]
    public void A_Type_With_A_Derived_Type_Is_Told_Apart_From_A_Closed_One_By_Its_Own_Member()
        // A Child is a Parent, and has its kin: tested first by the kin, which Unsealed, closed, lacks.
        => Assert.Equal("Parent:member kin, Unsealed:member why", Forms("OneDerived", 400));

    [Fact]
    public void A_Member_Left_Out_When_Default_Is_Not_Always_Written()
        => Assert.Equal("Other:member reason, Counted:default", Forms("Ignored", 400));

    [Fact]
    public void Enum_Names_Separate_By_Their_Values()
        => Assert.Equal("Feeling:values mood [Calm,Angry], Forecast:values mood [Sunny,Rainy]", Forms("Names", 400));

    [Fact]
    public void Success_Bodies_That_May_Be_Null_Are_Told_Apart_And_Null_Is_None_Of_The_Forms()
        // The JSON null is a kind of its own, which no form has: the forms are split as without it.
        => Assert.Equal("ErrorInfo:member code, Other:member reason", Forms("Nullable", 200));

    [Fact]
    public void An_Arm_With_One_Body_Has_No_Forms()
        => Assert.Null(Forms("Kind", 200));

    private static ExtractionResult ExtractOnly(string actions) => SymbolExtractor.ExtractFromCompilation(CompilationFixture.Build($$"""
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        namespace Test;
        public sealed record ErrorInfo(string Code);
        public sealed record Other(string Reason);
        public sealed record Loose(string? Note);
        public sealed record Vague(string? Hint);
        [ApiController, Route("items")] public class ItemsController : ControllerBase
        {
            {{actions}}
        }
        """), new ExtractionOptions
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Test",
        Target = "typescript",
    });

    [Fact]
    public void A_Method_Whose_Only_Arm_Has_Several_Bodies_Returns_A_Result_That_Tells_Them_Apart()
    {
        // ADR 0038, addendum: several success forms make the method return a result, so the forms carry a kind.
        var result = ExtractOnly("""[HttpGet] public Results<Ok<ErrorInfo>, Ok<Other>> Bare() => default!;""");

        var arm = Assert.Single(result.Model.Rest.Single().Operations.Single().Responses);
        Assert.Equal(["ErrorInfo", "Other"], arm.Forms!.Select(f => Name(f.Type)));
        Assert.True(RestResults.IsResult(result.Model.Rest.Single().Operations.Single()));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void Forms_A_Result_Cannot_Tell_Apart_Are_Reported_For_What_They_Are()
    {
        var result = ExtractOnly("""[HttpGet] public Results<Ok<Loose>, Ok<Vague>> Bare() => default!;""");

        Assert.Null(Assert.Single(result.Model.Rest.Single().Operations.Single().Responses).Forms);
        var message = Assert.Single(result.Diagnostics, d => d.Code == "SW2004").Message;
        Assert.StartsWith("status 200 declares different bodies (Loose, Vague) that a client cannot tell apart", message, StringComparison.Ordinal);
        Assert.DoesNotContain("itself", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Method_With_One_Success_Form_Returns_Its_Body()
    {
        var result = ExtractOnly("""
            [HttpGet("one")] public Ok<ErrorInfo> One() => default!;
            [HttpGet("none")] public NoContent None() => default!;
            [HttpGet("two")] public Results<Ok<ErrorInfo>, Created<Other>> Two() => default!;
            [HttpGet("same")] public Results<Ok<ErrorInfo>, Ok<ErrorInfo>> Same() => default!;
            """);

        var operations = result.Model.Rest.Single().Operations.ToDictionary(o => o.Name, RestResults.IsResult);
        Assert.False(operations["One"]);
        Assert.False(operations["None"]);
        Assert.False(operations["Same"]);
        // Two success statuses are two arms: a result, as every method with several arms.
        Assert.True(operations["Two"]);
    }
}
