using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #199, ADR 0033: which fields the server reads from a payload and which it writes into one, as
/// System.Text.Json does it (<c>JsonMemberPremiseTests</c> in the .NET generator's tests shows
/// that with the real serializer), and as model binding does it for a query object.
/// </summary>
public sealed class FieldAccessTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;

        """;

    [Fact]
    public void A_Getter_Only_Value_Is_Written_And_Not_Read()
    {
        var fields = Fields("""
            public sealed class Subject
            {
                public int Page { get; set; } = 1;
                public int Size { get; set; } = 20;
                public int Offset => (Page - 1) * Size;
                public int Fixed { get; } = 5;
            }
            """);

        Assert.Equal(["Page:rw", "Size:rw", "Offset:w", "Fixed:w"], fields);
    }

    [Fact]
    public void A_Getter_Only_Collection_Or_Object_Is_Not_Read_From_Json()
    {
        var fields = Fields("""
            public sealed class Inner { public string? Name { get; set; } }
            public sealed class Subject
            {
                public List<string> Tags { get; } = new();
                public Dictionary<string, int> Counts { get; } = new();
                public Inner Inner { get; } = new();
            }
            """);

        Assert.Equal(["Tags:w", "Counts:w", "Inner:w"], fields);
    }

    [Fact]
    public void A_Getter_Only_Collection_Or_Object_Is_Read_Where_Populate_Is_Asked_For()
    {
        Assert.Equal(["Tags:rw", "Other:w"], Fields("""
            public sealed class Subject
            {
                [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
                public List<string> Tags { get; } = new();
                public List<string> Other { get; } = new();
            }
            """));

        Assert.Equal(["Tags:rw", "Inner:rw", "Count:w"], Fields("""
            public sealed class Inner { public string? Name { get; set; } }

            [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
            public sealed class Subject
            {
                public List<string> Tags { get; } = new();
                public Inner Inner { get; } = new();
                public int Count { get; }
            }
            """));
    }

    [Fact]
    public void Init_And_Required_Are_Read()
        => Assert.Equal(["Name:rw", "Code:rw"], Fields("""
            public sealed class Subject
            {
                public string? Name { get; init; }
                public required string Code { get; set; }
            }
            """));

    [Fact]
    public void A_Non_Public_Setter_Is_Not_Read_Unless_It_Has_JsonInclude()
        => Assert.Equal(["Private:w", "Internal:w", "Protected:w", "Included:rw"], Fields("""
            public class Subject
            {
                public string? Private { get; private set; }
                public string? Internal { get; internal set; }
                public string? Protected { get; protected set; }
                [JsonInclude] public string? Included { get; private set; }
            }
            """));

    [Fact]
    public void A_Non_Public_Or_Missing_Getter_Is_Not_Written_Unless_It_Has_JsonInclude()
        => Assert.Equal(["Hidden:r", "Included:rw", "SetOnly:r"], Fields("""
            public class Subject
            {
                public string? Hidden { private get; set; }
                [JsonInclude] public string? Included { private get; set; }
                public string? SetOnly { set { } }
            }
            """));

    [Fact]
    public void A_Positional_Record_Reads_Its_Parameters_And_Not_Its_Getter_Only_Members()
        => Assert.Equal(["Name:rw", "Count:rw", "Twice:w"], Fields("""
            public sealed record Subject(string Name, int Count = 3)
            {
                public int Twice => Count * 2;
            }
            """));

    [Fact]
    public void A_Getter_Only_Property_Is_Read_Through_The_Parameter_Of_The_Constructor_The_Serializer_Uses()
    {
        // The only public constructor.
        Assert.Equal(["Name:rw", "Other:w"], Fields("""
            public sealed class Subject
            {
                public Subject(string name) => Name = name;
                public string Name { get; }
                public int Other { get; }
            }
            """));

        // A constructor without parameters wins.
        Assert.Equal(["Name:w"], Fields("""
            public sealed class Subject
            {
                public Subject() { }
                public Subject(string name) => Name = name;
                public string? Name { get; }
            }
            """));

        // Unless another one has [JsonConstructor].
        Assert.Equal(["Name:rw"], Fields("""
            public sealed class Subject
            {
                public Subject() { }
                [JsonConstructor] public Subject(string name) => Name = name;
                public string? Name { get; }
            }
            """));
    }

    [Fact]
    public void JsonIgnore_Follows_Its_Condition()
        => Assert.Equal(["Never:rw", "WhenNull:rw", "WhenDefault:rw", "NotRead:w", "NotWritten:r"], Fields("""
            public sealed class Subject
            {
                [JsonIgnore] public string? Always { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.Always)] public string? AlwaysToo { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? Never { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WhenNull { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int WhenDefault { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)] public string? NotRead { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)] public string? NotWritten { get; set; }
            }
            """));

    [Fact]
    public void A_Property_That_Is_Neither_Read_Nor_Written_Is_No_Field()
        => Assert.Equal(["Kept:rw"], Fields("""
            public sealed class Subject
            {
                public string? Kept { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)] public string? Gone { private get; set; }
            }
            """));

    [Fact]
    public void A_Flattened_Base_Keeps_What_It_Reads()
        => Assert.Equal(["Id:rw", "Version:w", "Text:rw"], Fields("""
            public class Entity<TKey>
            {
                public TKey Id { get; set; } = default!;
                public int Version { get; }
            }
            public sealed class Subject : Entity<int> { public string? Text { get; set; } }
            """));

    [Fact]
    public void A_Query_Object_Reads_A_Getter_Only_Collection_And_Object_That_Model_Binding_Fills_In_Place()
    {
        // Model binding adds to the collection it finds and sets the members of the object it
        // finds (QueryObjectBindingTests); a value still needs its setter.
        var fields = Fields(
            """
            public sealed class Sort { public string? Field { get; set; } }
            public sealed class Subject
            {
                public int Page { get; set; } = 1;
                public int Offset => Page * 20;
                public List<string> Tags { get; } = new();
                public Sort Sort { get; } = new();
            }
            """,
            action: "[HttpGet] public IActionResult Find([FromQuery] Subject subject) => throw null!;");

        // The object is only sent, so the member the server never reads is in no shape and gone.
        Assert.Equal(["Page:rw", "Tags:rw", "Sort:rw"], fields);
    }

    // ── A member is read for the type that is deserialized ──

    [Fact]
    public void A_Getter_Only_Member_Of_A_Base_Is_Read_For_The_Derived_Type_Whose_Constructor_Binds_It()
    {
        const string Types = """
            public abstract class Entity
            {
                protected Entity(System.Guid id) => Id = id;
                public System.Guid Id { get; }
            }
            public sealed class Subject : Entity
            {
                public Subject(System.Guid id, string name) : base(id) => Name = name;
                public string Name { get; }
            }
            """;

        // The record redeclares the member with what holds for it; the base keeps its own facts.
        Assert.Equal(["Id:rw", "Name:rw"], Fields(Types));
        Assert.Equal(["Id:w"], Fields(Types, type: "Test.Entity"));
    }

    [Fact]
    public void A_Member_The_Base_Reads_Through_Its_Constructor_Is_Not_Read_For_A_Derived_Type_That_Does_Not_Bind_It()
    {
        const string Types = """
            public class Tag
            {
                public Tag(string label) => Label = label;
                public string Label { get; }
            }
            public sealed class Subject : Tag
            {
                public Subject() : base("fixed") { }
                public int Weight { get; set; }
            }
            """;
        const string Action = "[HttpPost] public ActionResult<Subject> Echo(Subject subject) => throw null!; [HttpPost(\"t\")] public ActionResult<Tag> Tag(Tag tag) => throw null!;";

        Assert.Equal(["Label:w", "Weight:rw"], Fields(Types, Action));
        Assert.Equal(["Label:rw"], Fields(Types, Action, type: "Test.Tag"));
    }

    [Fact]
    public void A_Member_Of_A_Flattened_Base_Is_Read_For_The_Record_It_Is_Flattened_Into()
        => Assert.Equal(["Id:rw", "Name:rw"], Fields("""
            public abstract class Entity<TKey>
            {
                protected Entity(TKey id) => Id = id;
                public TKey Id { get; }
            }
            public sealed class Subject : Entity<int>
            {
                public Subject(int id, string name) : base(id) => Name = name;
                public string Name { get; }
            }
            """));

    [Fact]
    public void A_Member_Of_A_Base_Above_The_Named_Base_Is_Read_For_The_Derived_Type_Too()
        => Assert.Equal(["Id:rw", "Name:rw"], Fields("""
            public abstract class Root
            {
                protected Root(int id) => Id = id;
                public int Id { get; }
            }
            public abstract class Middle : Root
            {
                protected Middle(int id) : base(id) { }
                public string? Note { get; set; }
            }
            public sealed class Subject : Middle
            {
                public Subject(int id, string name) : base(id) => Name = name;
                public string Name { get; }
            }
            """));

    [Fact]
    public void A_Variant_Reads_The_Member_Of_Its_Polymorphic_Base_That_Its_Constructor_Binds()
    {
        const string Types = """
            [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            [JsonDerivedType(typeof(Subject), "subject")]
            [JsonDerivedType(typeof(Other), "other")]
            public abstract class Shape
            {
                protected Shape(string label) => Label = label;
                public string Label { get; }
            }
            public sealed class Subject : Shape
            {
                public Subject(string label, int size) : base(label) => Size = size;
                public int Size { get; }
            }
            public sealed class Other : Shape
            {
                public Other() : base("other") { }
            }
            """;
        const string Action = "[HttpPost] public ActionResult<Shape> Echo(Shape shape) => throw null!;";

        Assert.Equal(["Label:rw", "Size:rw"], Fields(Types, Action));
        Assert.Equal(["Label:w"], Fields(Types, Action, type: "Test.Shape"));
        Assert.Empty(Fields(Types, Action, type: "Test.Other"));
    }

    [Fact]
    public void JsonRequired_Makes_A_Member_Required_Like_The_Required_Modifier()
    {
        var compilation = CompilationFixture.Build(Usings + """
            namespace Test
            {
                public sealed class Subject
                {
                    [JsonRequired] public string? Code { get; set; }
                    public string? Free { get; set; }
                }
                [ApiController, Route("s")] public class SubjectsController : ControllerBase
                {
                    [HttpPost] public ActionResult<Subject> Echo(Subject subject) => throw null!;
                }
            }
            """);
        var subject = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model.Types.OfType<RecordType>().Single();

        Assert.Equal([true, false], subject.Fields.Select(f => f.IsRequired));
        Assert.Equal([true, true], subject.Fields.Select(f => f.IsNullable));
    }

    /// <summary>The own fields of <c>Test.Subject</c>, or of another record, as <c>Name:rw</c>, <c>Name:r</c> or <c>Name:w</c>.</summary>
    private static List<string> Fields(
        string types,
        string action = "[HttpPost] public ActionResult<Subject> Echo(Subject subject) => throw null!;",
        string type = "Test.Subject")
    {
        var compilation = CompilationFixture.Build(Usings + "namespace Test {\n" + types + "\n"
            + "[ApiController, Route(\"subjects\")] public class SubjectsController : ControllerBase { " + action + " } }");
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
        var subject = result.Model.Types.OfType<RecordType>().Single(t => t.Id.Value == type);
        return subject.Fields
            .Select(f => f.Name + ":" + (f.IsReadByServer ? "r" : "") + (f.IsWrittenByServer ? "w" : ""))
            .ToList();
    }
}
