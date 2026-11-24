using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #200, ADR 0033: the server may leave a key out of what it writes only where an ignore
/// condition applies, from the serializer's <c>DefaultIgnoreCondition</c> or from a
/// <c>[JsonIgnore(Condition = …)]</c> on the property (<c>JsonMemberPremiseTests</c> shows what
/// the real serializer does). Nullability and <c>IsRequired</c> are untouched by it.
/// </summary>
public sealed class ResponseOmissionTests
{
    private const string Subject = """
        public sealed class Subject
        {
            public required string Name { get; init; }
            public string? Note { get; set; }
            public int Count { get; set; }
            public int? Limit { get; set; }
            public List<string>? Tags { get; set; }
            public Inner? Inner { get; set; }
        }
        public sealed class Inner { public string? Text { get; set; } }
        """;

    [Fact]
    public void Without_An_Ignore_Condition_The_Server_Leaves_Nothing_Out()
        => Assert.Empty(Omittable(Subject));

    [Fact]
    public void WhenWritingNull_In_The_Options_Leaves_Out_What_Can_Be_Null()
        => Assert.Equal(
            ["Note", "Limit", "Tags", "Inner"],
            Omittable(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));

    [Fact]
    public void WhenWritingDefault_In_The_Options_Also_Leaves_Out_A_Value_Type()
        => Assert.Equal(
            ["Note", "Count", "Limit", "Tags", "Inner"],
            Omittable(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;"));

    [Fact]
    public void The_Condition_Reaches_Nested_Types()
    {
        var model = Extract(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;");

        Assert.True(Field(model, "Test.Inner", "Text").MayBeOmittedByServer);
    }

    [Fact]
    public void Nullability_And_Requiredness_Stay_As_They_Are()
    {
        var plain = Extract(Subject);
        var ignoring = Extract(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;");

        foreach (var name in new[] { "Name", "Note", "Count", "Limit", "Tags", "Inner" })
        {
            Assert.Equal(Field(plain, "Test.Subject", name).IsNullable, Field(ignoring, "Test.Subject", name).IsNullable);
            Assert.Equal(Field(plain, "Test.Subject", name).IsRequired, Field(ignoring, "Test.Subject", name).IsRequired);
        }
    }

    [Fact]
    public void A_Condition_On_The_Property_Leaves_Its_Key_Out_Without_One_In_The_Options()
        => Assert.Equal(["WhenNull", "WhenDefault", "DefaultOfNullable"], Omittable("""
            public sealed class Subject
            {
                public string? Plain { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WhenNull { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string NeverNull { get; set; } = "";
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int NoNull { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int WhenDefault { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int? DefaultOfNullable { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string DefaultOfText { get; set; } = "";
            }
            """));

    [Fact]
    public void A_Condition_On_The_Property_Wins_Over_The_Options()
        => Assert.Equal(["Plain"], Omittable(
            """
            public sealed class Subject
            {
                public string? Plain { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? Never { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)] public string? NotRead { get; set; }
            }
            """,
            "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));

    [Fact]
    public void A_Positional_Record_Follows_The_Same_Rule()
    {
        const string Record = "public sealed record Subject(string Name, string? Note = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hint = null);";

        Assert.Equal(["Hint"], Omittable(Record));
        Assert.Equal(["Note", "Hint"], Omittable(Record, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));
    }

    [Fact]
    public void A_Member_Whose_Type_Is_A_Type_Parameter_May_Be_Left_Out_Where_Some_Type_Argument_Is()
    {
        // The model has one record for every Envelope<…>: for an int the default is left out,
        // for a string the null.
        const string Types = """
            public sealed class Subject<T, TValue> where TValue : struct
            {
                public T Any { get; set; } = default!;
                public TValue Value { get; set; }
                public TValue? Maybe { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public T Own { get; set; } = default!;
                [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public T Kept { get; set; } = default!;
            }
            """;
        const string Action = "[HttpPost] public ActionResult<Subject<int, int>> Echo(Subject<string, int> subject) => throw null!;";

        Assert.Equal(["Own"], Omittable(Types, action: Action, type: "Test.Subject<T, TValue>"));
        // A type parameter that is a non-nullable value type is never null.
        Assert.Equal(
            ["Any", "Maybe", "Own"],
            Omittable(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;", action: Action, type: "Test.Subject<T, TValue>"));
        Assert.Equal(
            ["Any", "Value", "Maybe", "Own"],
            Omittable(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;", action: Action, type: "Test.Subject<T, TValue>"));
    }

    [Fact]
    public void A_Reference_Without_Nullable_Annotations_May_Be_Left_Out_When_Null()
    {
        // Nullable reference types switched off: nothing says that the member is never null,
        // and the server leaves it out when it is.
        const string Types = """
            #nullable disable
            public sealed class Subject
            {
                public string Name { get; set; }
                public Subject Next { get; set; }
                public int Number { get; set; }
            }
            #nullable restore
            """;

        Assert.Empty(Omittable(Types));
        Assert.Equal(["Name", "Next"], Omittable(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));
        Assert.Equal(["Name", "Next", "Number"], Omittable(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;"));

        // How its nullability is typed is not touched.
        var model = Extract(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;");
        Assert.False(Field(model, "Test.Subject", "Name").IsNullable);
    }

    [Fact]
    public void Only_The_Modifier_And_The_Two_Attributes_Make_A_Member_Explicitly_Required()
    {
        var model = Extract("""
            public sealed record Subject(string Positional, int Number)
            {
                public required string? Modifier { get; set; }
                [JsonRequired] public string? Json { get; set; }
                [System.ComponentModel.DataAnnotations.Required] public string? Annotation { get; set; }
                public string Plain { get; set; } = "";
            }
            """);

        var subject = model.Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Subject");
        Assert.Equal(["Modifier", "Json", "Annotation"], subject.Fields.Where(f => f.IsExplicitlyRequired).Select(f => f.Name));
        Assert.Equal(["Positional", "Number", "Modifier", "Json", "Annotation"], subject.Fields.Where(f => f.IsRequired).Select(f => f.Name));
    }

    [Fact]
    public void The_Request_Shape_Does_Not_Demand_A_Key_The_Response_Shape_May_Lack_Unless_It_Is_Explicitly_Required()
    {
        const string Types = """
            public sealed record Subject(string Name, string? Text, int Count)
            {
                public required string? Key { get; set; }
            }
            """;

        Assert.Equal(["Name", "Text", "Count", "Key"], RequiredInRequest(Types));
        Assert.Equal(["Name", "Count", "Key"], RequiredInRequest(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));
        // `Name` is a reference that is never null, so the server never leaves it out.
        Assert.Equal(["Name", "Key"], RequiredInRequest(Types, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;"));
    }

    [Fact]
    public void The_Config_Override_Wins_Over_The_Detected_Condition()
    {
        Assert.Equal(["Note", "Limit", "Tags", "Inner"], Omittable(Subject, config: """
            serialization:
              rest:
                defaultIgnoreCondition: whenWritingNull
            """));

        Assert.Empty(Omittable(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;", config: """
            serialization:
              rest:
                defaultIgnoreCondition: never
            """));
    }

    [Fact]
    public void The_Model_Says_Which_Condition_It_Was_Built_With()
    {
        Assert.Equal(IgnoreCondition.Never, Extract(Subject).Serialization.Rest.DefaultIgnoreCondition);
        Assert.Equal(
            IgnoreCondition.WhenWritingDefault,
            Extract(Subject, "o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;").Serialization.Rest.DefaultIgnoreCondition);
    }

    [Fact]
    public void ProblemDetails_Leaves_Out_Its_Null_Members_Under_Any_Options()
    {
        var model = Extract(Subject, action: "[HttpGet, ProducesResponseType(typeof(ValidationProblemDetails), 400)] public ActionResult<Subject> Get() => throw null!;");

        var problem = model.Types.OfType<RecordType>().Single(t => t.Name == "ProblemDetails");
        Assert.All(problem.Fields, f => Assert.True(f.MayBeOmittedByServer, f.Name));
        // The server always writes `errors`.
        Assert.False(Field(model, "Microsoft.AspNetCore.Http.HttpValidationProblemDetails", "Errors").MayBeOmittedByServer);
    }

    private const string EchoAction = "[HttpPost] public ActionResult<Subject> Echo(Subject subject) => throw null!;";

    private static List<string> Omittable(string types, string options = "", string? config = null, string action = EchoAction, string type = "Test.Subject")
        => Extract(types, options, config, action).Types.OfType<RecordType>().Single(t => t.Id.Value == type)
            .Fields.Where(f => f.MayBeOmittedByServer).Select(f => f.Name).ToList();

    private static List<string> RequiredInRequest(string types, string options = "")
        => Extract(types, options).Types.OfType<RecordType>().Single(t => t.Id.Value == "Test.Subject")
            .Fields.Where(f => !TypeShapes.IsOptionalIn(f, TypeDirections.Sent)).Select(f => f.Name).ToList();

    private static FieldShape Field(Model model, string type, string field)
        => model.Types.OfType<RecordType>().Single(t => t.Id.Value == type).Fields.Single(f => f.Name == field);

    private static Model Extract(
        string types,
        string options = "",
        string? config = null,
        string action = EchoAction)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test
            {
                {{types}}

                public static class Startup
                {
                    public static void Register(IServiceCollection services)
                        => services.AddControllers().AddJsonOptions(o => { {{options}} });
                }

                [ApiController, Route("subjects")]
                public class SubjectsController : ControllerBase
                {
                    {{action}}
                }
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
            Config = config is null ? null : ConfigLoader.Parse(config),
        }).Model;
    }
}
