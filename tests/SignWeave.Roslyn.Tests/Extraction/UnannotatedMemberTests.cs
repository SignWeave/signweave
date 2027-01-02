using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #354, ADR 0002 (addendum): a member of a reference type without nullable annotations may be
/// null, as a body and the result of a hub method of such a type may be. What the server sends and
/// accepts for one is pinned by <c>UnannotatedMemberRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class UnannotatedMemberTests
{
    private const string Types = """
        #nullable disable
        public class Note<T> : Base<string>
        {
            public int Id { get; set; }
            public string Text { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string LeftOut { get; set; }
            public Note<T> Next { get; set; }
            public List<string> Tags { get; set; }
            public byte[] Data { get; set; }
            public object Any { get; set; }
            public string WithDefault { get; set; } = "";
            public string Computed => Text + Id;
            public int? Count { get; set; }
            [JsonInclude] public string Field;
            [Required] public string Demanded { get; set; }
            [Required, JsonInclude] public string DemandedField;
            [JsonRequired] public string WithKey { get; set; }
            public required string WithModifier { get; set; }
            public T Value { get; set; }
        }

        public class Base<T>
        {
            public T Inherited { get; set; }
        }
        #nullable restore

        public class Annotated
        {
            public string Never { get; set; } = "";
            public string? Maybe { get; set; }
        }
        """;

    private static ExtractionResult Extract(string source, string actions)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.ComponentModel.DataAnnotations;
            using System.Text.Json.Serialization;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;

            namespace Test;

            {{source}}

            [ApiController, Route("notes")]
            public sealed class NotesController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test", Target = "typescript" });
    }

    private static IReadOnlyList<FieldShape> Fields(ExtractionResult result, string type)
        => result.Model.Types.OfType<RecordType>().Single(t => t.Name == type).Fields;

    [Fact]
    public void A_Member_Of_A_Reference_Type_Without_Annotations_May_Be_Null()
    {
        var result = Extract(Types, "[HttpGet] public Note<int> Get() => default!; [HttpGet(\"annotated\")] public Annotated Other() => default!;");

        var note = Fields(result, "Note");
        Assert.Equal(
            ["Text", "LeftOut", "Next", "Tags", "Data", "Any", "WithDefault", "Computed", "Count", "Field", "WithKey", "WithModifier"],
            note.Where(f => f.IsNullable && f.Name != "Inherited").Select(f => f.Name));
        // The member of a base closed over string is a string of this code.
        Assert.True(note.Single(f => f.Name == "Inherited").IsNullable);
        // [Required] refuses a null, a value type has none, and a type parameter is what its argument is.
        Assert.Equal(["Demanded", "DemandedField", "Id", "Value"], note.Where(f => !f.IsNullable).Select(f => f.Name).Order(StringComparer.Ordinal));
        // The elements of a list say nothing either, and stay as they are.
        Assert.False(Assert.IsType<ListTypeRef>(note.Single(f => f.Name == "Tags").Type).ElementNullable);

        Assert.Equal(["Maybe"], Fields(result, "Annotated").Where(f => f.IsNullable).Select(f => f.Name));
    }

    [Fact]
    public void Required_On_The_Parameter_Of_A_Positional_Record_Or_A_Class_Derived_From_It_Counts()
    {
        var result = Extract("""
            #nullable disable
            public sealed class DemandedAttribute : RequiredAttribute;
            public record Draft([Required] string Title, string Text, [Required] List<string> Tags, [Demanded] string Mine);
            public record Filter([Required] string Scope, string Text, [Required] List<int> Ids);
            #nullable restore
            """, "[HttpPost] public void Post(Draft draft, [FromQuery] Filter filter) { }");

        Assert.Equal(["Text"], Fields(result, "Draft").Where(f => f.IsNullable).Select(f => f.Name));
        var filter = result.Model.Rest.Single().Operations.Single().Parameters.Single(p => p.Location == RestParameterLocation.Query);
        Assert.Equal(["Text"], filter.QueryMembers!.Where(f => f.IsNullable).Select(f => f.Field));
    }

    [Fact]
    public void What_A_Request_Needs_Stays_As_It_Is()
    {
        var note = Fields(Extract(Types, "[HttpPost] public void Post(Note<int> note) { }"), "Note");

        // The client asks for such a member (ADR 0033); an initializer is a default.
        Assert.True(note.Single(f => f.Name == "Text").IsRequired);
        Assert.False(note.Single(f => f.Name == "WithDefault").IsRequired);
        Assert.Equal(["Demanded", "DemandedField", "WithKey", "WithModifier"], note.Where(f => f.IsExplicitlyRequired).Select(f => f.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_Argument_Of_An_Event_May_Be_Null_And_A_Parameter_Of_A_Hub_Method_Is_As_Before()
    {
        var result = Extract("""
            #nullable disable
            public interface INotes { Task Changed(string text, int count); }
            public sealed class NotesHub : Hub<INotes> { public Task Send(string text) => Task.CompletedTask; }
            #nullable restore
            """, "[HttpGet] public int Get() => 1;");

        var hub = result.Model.Hubs.Single();
        Assert.Equal([true, false], hub.ReceiverMethods.Single().Parameters.Select(p => p.IsNullable));
        Assert.Equal([false], hub.ServerMethods.Single().Parameters.Select(p => p.IsNullable));
    }

    [Theory]
    // The key tells the form, and the server writes it also for a null.
    [InlineData("#nullable disable", "string", true)]
    [InlineData("#nullable enable", "string", true)]
    // Code that says it may be null is no evidence (ADR 0038), as before.
    [InlineData("#nullable enable", "string?", false)]
    // Left out when it is null, it tells nothing.
    [InlineData("#nullable disable", "[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string", false)]
    public void Two_Bodies_Are_Told_Apart_By_A_Member_That_May_Be_Null(string context, string member, bool told)
    {
        var attribute = member.StartsWith('[') ? member[..(member.IndexOf(']') + 1)] : "";
        var type = member[attribute.Length..].Trim();
        var typed = Extract($$"""
            {{context}}
            public sealed class Refusal { {{attribute}} public {{type}} Reason { get; set; } }
            public sealed class Conflict { {{attribute}} public {{type}} Holder { get; set; } }
            #nullable restore
            """, "[HttpGet] public Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Conflict<Refusal>, Microsoft.AspNetCore.Http.HttpResults.Conflict<Conflict>> Get() => default!;");

        var arm = typed.Model.Rest.Single().Operations.Single().Responses.Single(r => r.StatusCode == 409);
        Assert.Equal(told, arm.Forms is not null);
        Assert.Equal(!told, typed.Diagnostics.Any(d => d.Code == "SW2004"));
    }
}
