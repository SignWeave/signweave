using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #337: a body is optional in the model where the server accepts a request without it. What the
/// framework accepts is pinned by <c>OptionalBodyBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class OptionalBodyTests
{
    private static ExtractionResult Extract(string actions, string controller = "[ApiController] [Route(\"api\")] public sealed class ThingsController : ControllerBase", string target = "dotnet")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Collections.Generic;
            using System.ComponentModel.DataAnnotations;
            using System.Text.Json;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            public record Item(int Id);
            public struct Spot { public int X { get; set; } }
            public enum Kind { One, Two }
            public sealed class MustAttribute : RequiredAttribute { }
            public sealed class StrictAttribute : FromBodyAttribute { public StrictAttribute() { EmptyBodyBehavior = EmptyBodyBehavior.Disallow; } }
            #nullable disable
            public abstract class OldBase<T> : ControllerBase
            {
                [HttpPost("exact")] public void Exact([FromBody] T item) { }
            }
            #nullable restore
            public abstract class Base<T> : ControllerBase
            {
                [HttpPost("maybe")] public void Maybe([FromBody] T? item) { }
                [HttpPost("exact")] public void Exact([FromBody] T item) { }
            }
            public abstract class Top : ControllerBase
            {
                [HttpPost("refused")] public virtual void Refused([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow)] Item? item) { }
                [HttpPost("allowed")] public virtual void Allowed([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] int item) { }
                [HttpPost("needed")] public virtual void Needed([FromBody, Required] Item? item) { }
            }
            {{controller}}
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
        });
    }

    private static IReadOnlyList<RestOperation> Operations(ExtractionResult result) => result.Model.Rest.Single().Operations;

    [Theory]
    // Nullable: said by [FromBody] or inferred, with and without a default.
    [InlineData("[FromBody] Item? item", true)]
    [InlineData("Item? item", true)]
    [InlineData("[FromBody] Item? item = null", true)]
    [InlineData("Item? item = null", true)]
    [InlineData("[FromBody] int? item", true)]
    [InlineData("[FromBody] Spot? item", true)]
    [InlineData("[FromBody] Kind? item", true)]
    [InlineData("[FromBody] string? item", true)]
    [InlineData("List<int>? item", true)]
    [InlineData("[FromBody] JsonElement? item", true)]
    // Not nullable.
    [InlineData("[FromBody] Item item", false)]
    [InlineData("Item item", false)]
    [InlineData("[FromBody] int item", false)]
    [InlineData("List<Item?> item", false)]
    [InlineData("[FromBody] JsonElement item", false)]
    // A C# default is the value without a body, of any type.
    [InlineData("[FromBody] int item = 5", true)]
    [InlineData("Item item = null!", true)]
    // [Required] refuses the null, also in an attribute derived from it. [BindRequired] means nothing.
    [InlineData("[FromBody, Required] Item? item", false)]
    [InlineData("[Required] Item? item = null", false)]
    [InlineData("[FromBody, Must] int? item", false)]
    [InlineData("[FromBody, BindRequired] Item? item", true)]
    // EmptyBodyBehavior.
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow)] Item? item", false)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow)] Item? item = null", false)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Default)] Item? item", true)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Default)] Item item", false)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] Item? item", true)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] Item item", false)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] int item", true)]
    // What an attribute of the backend's own sets in its constructor is not read.
    [InlineData("[Strict] Item? item", false)]
    [InlineData("[Strict(EmptyBodyBehavior = EmptyBodyBehavior.Default)] Item? item", true)]
    public void A_Body_Is_Optional_Where_The_Server_Accepts_A_Request_Without_It(string parameter, bool optional)
    {
        foreach (var target in new[] { "dotnet", "typescript" })
            Assert.Equal(optional, Operations(Extract($"[HttpPost] public void Post({parameter}) {{ }}", target: target)).Single().Body!.IsOptional);
    }

    [Theory]
    // Code without nullable annotations says nothing about null: the body stays required.
    [InlineData("[FromBody] Item item", false)]
    [InlineData("Item item", false)]
    [InlineData("[FromBody] Item item = null", true)]
    [InlineData("[FromBody] int? item", true)]
    [InlineData("[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] Item item", true)]
    public void Without_Nullable_Annotations_The_Source_Has_To_Say_It(string parameter, bool optional)
        => Assert.Equal(optional, Operations(Extract($"\n#nullable disable\n[HttpPost] public void Post({parameter}) {{ }}\n#nullable restore\n")).Single().Body!.IsOptional);

    [Theory]
    [InlineData("[FromBody] Item? item", true)]
    [InlineData("[FromBody] Item item", false)]
    [InlineData("[FromBody, Required] Item? item", false)]
    public void A_Controller_Without_ApiController_Follows_The_Same_Rule(string parameter, bool optional)
        => Assert.Equal(optional, Operations(Extract(
            $"[HttpPost] public void Post({parameter}) {{ }}", "[Route(\"api\")] public sealed class ThingsController : ControllerBase")).Single().Body!.IsOptional);

    [Theory]
    // The T? of a generic base is T itself for a value type (#477).
    [InlineData("int", false, false)]
    [InlineData("int?", true, true)]
    [InlineData("Item", true, false)]
    [InlineData("Item?", true, true)]
    public void A_Body_Of_A_Generic_Base_Is_What_The_Argument_Makes_It(string argument, bool maybe, bool exact)
    {
        var operations = Operations(Extract("", $"[ApiController] [Route(\"api\")] public sealed class ThingsController : Base<{argument}>"));

        Assert.Equal(maybe, operations.Single(o => o.Name == "Maybe").Body!.IsOptional);
        Assert.Equal(exact, operations.Single(o => o.Name == "Exact").Body!.IsOptional);
    }

    /// <summary>The framework looks at the parameter of the base, whose code says nothing about null.</summary>
    [Theory]
    [InlineData("Item?", false)]
    [InlineData("int?", true)]
    public void A_Body_Of_A_Generic_Base_Without_Annotations_Stays_Required(string argument, bool optional)
        => Assert.Equal(optional, Operations(Extract("", $"[ApiController] [Route(\"api\")] public sealed class ThingsController : OldBase<{argument}>")).Single().Body!.IsOptional);

    [Fact]
    public void An_Override_Has_The_Required_Of_What_It_Overrides_And_Not_Its_EmptyBodyBehavior()
    {
        var operations = Operations(Extract(
            """
            public override void Refused(Item? item) { }
            public override void Allowed([FromBody] int item) { }
            public override void Needed(Item? item) { }
            """,
            "[ApiController] [Route(\"api\")] public sealed class ThingsController : Top"));

        Assert.True(operations.Single(o => o.Name == "Refused").Body!.IsOptional);
        Assert.False(operations.Single(o => o.Name == "Allowed").Body!.IsOptional);
        Assert.False(operations.Single(o => o.Name == "Needed").Body!.IsOptional);
    }

    /// <summary>A request without a content type may reach the other of two actions that <c>[Consumes]</c> tells apart, so the client has to send the body.</summary>
    [Fact]
    public void A_Body_That_Tells_The_Action_Apart_From_Another_Is_Required()
    {
        var operations = Operations(Extract(
            """
            [HttpPost("shared"), Consumes("application/json")] public void AsJson([FromBody] Item? item) { }
            [HttpPost("shared"), Consumes("text/plain")] public void AsText() { }
            [HttpPost("alone"), Consumes("application/json")] public void Alone([FromBody] Item? item) { }
            """));

        Assert.Equal(["Alone", "AsJson"], operations.Select(o => o.Name));
        Assert.True(operations[0].Body!.IsOptional);
        Assert.False(operations[1].Body!.IsOptional);
    }

    /// <summary>The client has no method for the other action, and the server reaches it all the same.</summary>
    [Theory]
    [InlineData("[HttpPost(\"save\"), SignWeave.ClientExclude] public void Reset() { }", "", false)]
    [InlineData("", "[HttpPost(\"save\")] public void Reset() { }", false)]
    [InlineData("", "[HttpPost(\"/API/Save\")] public void Reset() { }", false)]
    [InlineData("", "[Route(\"save\")] public void Reset() { }", false)]
    [InlineData("", "[HttpPut(\"save\")] public void Reset() { }", true)]
    [InlineData("", "[HttpPost(\"saved\")] public void Reset() { }", true)]
    public void Another_Action_Of_The_Route_Counts_Wherever_It_Is(string beside, string elsewhere, bool optional)
    {
        var result = Extract($$"""
                [HttpPost("save"), Consumes("application/json")] public void Save([FromBody] Item? item) { }
                {{beside}}
            }
            [ApiController, Route("api")] public sealed class OtherController : ControllerBase
            {
                {{elsewhere}}
            """);

        Assert.Equal(optional, result.Model.Rest.Single(r => r.Name == "Things").Operations.Single(o => o.Name == "Save").Body!.IsOptional);
    }

    /// <summary>What <c>SW2013</c> says about a body on GET is true of an optional one as well.</summary>
    [Theory]
    [InlineData("Item? item", "accepts a request without that body")]
    [InlineData("Item item", "answers a request without that body with an error")]
    public void The_Warning_About_A_Body_On_Get_Says_What_The_Server_Does(string parameter, string said)
    {
        foreach (var target in new[] { "dotnet", "typescript" })
            Assert.Contains(said, Extract($"[HttpGet] public void Get({parameter}) {{ }}", target: target).Diagnostics.Single(d => d.Code == "SW2013").Message, StringComparison.Ordinal);
    }
}
