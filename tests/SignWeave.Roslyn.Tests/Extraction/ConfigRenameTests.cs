using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #85: <c>renames</c> of a target in <c>signweave.yaml</c>, the counterpart to a type-level
/// <c>[ClientRename]</c> (ADR 0004, addendum): a type, a controller or a hub by its full name,
/// for that target only; the attribute wins; the name goes through the checks the attribute's
/// does; an entry that names no type of the backend is SW5004.
/// </summary>
public sealed class ConfigRenameTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace A.Contracts
        {
            public sealed record Item(int Id);
            public sealed record Page<T>(IReadOnlyList<T> Items);
            public sealed class Outer
            {
                public sealed record Inner(string Code);
            }
            [SignWeave.ClientRename("FromAttribute")] public sealed record Marked(int Id);
            public sealed record Unused(int Id);
        }

        namespace B.Contracts
        {
            public sealed record Item(string Key);
        }

        namespace A.Api
        {
            public interface ILiveEvents { Task Changed(A.Contracts.Item item); }
            public sealed class LiveHub : Hub<ILiveEvents> { }

            [ApiController, Route("api/things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("a")] public ActionResult<A.Contracts.Page<A.Contracts.Item>> GetA() => throw null!;
                [HttpGet("b")] public ActionResult<B.Contracts.Item> GetB() => throw null!;
                [HttpGet("inner")] public ActionResult<A.Contracts.Outer.Inner> GetInner() => throw null!;
                [HttpGet("marked")] public ActionResult<A.Contracts.Marked> GetMarked() => throw null!;
            }
        }
        """;

    private static readonly Microsoft.CodeAnalysis.Compilation Compilation = CompilationFixture.Build(Backend);

    private static ExtractionResult Extract(string target, string renames, string? targetBlockName = null)
    {
        var name = targetBlockName ?? target;
        var adapter = name == target ? "" : $"\n    adapter: {target}";
        var yaml = $"targets:\n  - name: {name}{adapter}\n    renames:\n{renames}";
        return SymbolExtractor.ExtractFromCompilation(Compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = name,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(ConfigLoader.Parse(yaml)),
        });
    }

    private const string ResolvesTheCollision = "      B.Contracts.Item: KeyedItem\n";

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    [InlineData("dotnet")]
    public void An_Entry_Renames_The_Type_For_Its_Target(string target)
    {
        var model = Extract(target, ResolvesTheCollision).Model;

        Assert.Contains(model.Types, t => t.Id.Value == "B.Contracts.Item" && t.Name == "KeyedItem");
        Assert.Contains(model.Types, t => t.Id.Value == "A.Contracts.Item" && t.Name == "Item");
    }

    [Fact]
    public void Another_Target_Keeps_The_Name_And_Has_The_Collision()
    {
        var yaml = "targets:\n  - name: typescript\n    renames:\n" + ResolvesTheCollision + "  - name: dotnet\n";
        var ex = Assert.Throws<ExtractionException>(() => SymbolExtractor.ExtractFromCompilation(Compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(ConfigLoader.Parse(yaml)),
        }));

        Assert.Contains("'A.Contracts.Item' and 'B.Contracts.Item' would both be emitted as 'Item'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("or an entry in the target's renames in signweave.yaml", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Consumer_Target_Has_Its_Own_Renames()
    {
        var model = Extract("vue", ResolvesTheCollision, targetBlockName: "admin").Model;

        Assert.Contains(model.Types, t => t.Id.Value == "B.Contracts.Item" && t.Name == "KeyedItem");
    }

    [Theory]
    [InlineData("A.Contracts.Outer.Inner")]
    [InlineData("A.Contracts.Outer+Inner")]
    public void A_Nested_Type_Is_Named_With_Its_Containing_Type(string key)
    {
        var model = Extract("typescript", ResolvesTheCollision + $"      {key}: InnerCode\n").Model;

        Assert.Contains(model.Types, t => t.Name == "InnerCode");
    }

    [Theory]
    [InlineData("A.Contracts.Page")]
    [InlineData("A.Contracts.Page<T>")]
    public void A_Generic_Type_Is_Named_By_Its_Definition_And_Renamed_With_Every_Type_Argument(string key)
    {
        var model = Extract("dotnet", ResolvesTheCollision + $"      \"{key}\": Paged\n").Model;

        Assert.Contains(model.Types, t => t.Id.Value.StartsWith("A.Contracts.Page", StringComparison.Ordinal) && t.Name == "Paged");
    }

    [Fact]
    public void A_Controller_And_A_Hub_Are_Renamed_Like_A_Type()
    {
        var model = Extract("typescript", ResolvesTheCollision + "      A.Api.ThingsController: Catalog\n      A.Api.LiveHub: Feed\n").Model;

        Assert.Equal(["Catalog"], model.Rest.Select(r => r.Name));
        Assert.Equal(["Feed"], model.Hubs.Select(h => h.Name));
    }

    [Fact]
    public void The_Attribute_Wins_And_The_Entry_Is_Reported()
    {
        var result = Extract("typescript", ResolvesTheCollision + "      A.Contracts.Marked: FromConfig\n");

        Assert.Contains(result.Model.Types, t => t.Name == "FromAttribute");
        var warning = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCatalog.IneffectiveConfigKey.Code);
        Assert.Equal("targets[typescript].renames.A.Contracts.Marked", warning.Subject);
        Assert.Equal(
            "has no effect: [ClientRename(\"FromAttribute\")] on A.Contracts.Marked renames it for the target 'typescript', and the attribute wins over the config. Delete the entry, or the attribute.",
            warning.Message);
    }

    [Fact]
    public void An_Entry_That_Names_No_Type_Of_The_Backend_Is_SW5004_With_The_Nearest_Name()
    {
        var result = Extract("typescript", ResolvesTheCollision + "      A.Contracts.Itme: Article\n");

        var warning = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCatalog.UnknownConfigType.Code);
        Assert.Equal("targets[typescript].renames.A.Contracts.Itme", warning.Subject);
        Assert.Equal(
            "the backend has no type 'A.Contracts.Itme', so the entry renames nothing. Write the type's full name, with its namespace and containing types. Did you mean 'A.Contracts.Item'?",
            warning.Message);
    }

    [Fact]
    public void A_Type_Of_The_Backend_That_The_Client_Does_Not_Have_Is_Not_Reported()
    {
        // As a [ClientRename] on a type nothing references (#176).
        var result = Extract("typescript", ResolvesTheCollision + "      A.Contracts.Unused: Spare\n");

        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW5004" or "SW5002");
    }

    [Theory]
    [InlineData("typescript", "my-item", "is no identifier (a letter or '_', then letters, digits and '_')")]
    [InlineData("typescript", "class", "is a keyword of TypeScript")]
    [InlineData("dotnet", "class", "is a keyword of C#")]
    public void A_Name_That_Cannot_Be_One_Is_Not_Applied_And_Reported(string target, string name, string why)
    {
        var result = Extract(target, ResolvesTheCollision + $"      A.Contracts.Outer.Inner: {name}\n");

        Assert.Contains(result.Model.Types, t => t.Id.Value == "A.Contracts.Outer.Inner" && t.Name == "Inner");
        var warning = Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCatalog.IneffectiveConfigKey.Code);
        Assert.Equal("targets[" + target + "].renames.A.Contracts.Outer.Inner", warning.Subject);
        Assert.Equal($"has no effect: '{name}' {why}. The type keeps its name.", warning.Message);
    }

    [Fact]
    public void A_Rename_Onto_A_Taken_Name_Is_A_Collision()
    {
        var ex = Assert.Throws<ExtractionException>(() => Extract("typescript", "      B.Contracts.Item: Inner\n      A.Contracts.Item: Spare\n"));

        Assert.Contains("'A.Contracts.Outer.Inner' and 'B.Contracts.Item' would both be emitted as 'Inner'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Renames_Nothing_Changes()
        => Assert.Throws<ExtractionException>(() => Extract("typescript", ""));
}
