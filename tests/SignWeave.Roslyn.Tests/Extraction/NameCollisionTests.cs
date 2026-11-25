using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// Issue #54: two emitted identifiers that would clash in the generated output fail extraction
/// with one <see cref="ExtractionException"/> instead of being silently merged or redeclared.
/// The check runs per target, after filters and renames.
/// </summary>
public sealed class NameCollisionTests
{
    private const string Hint = "[ClientRename(\"…\")] (optionally scoped with Targets = …), or an entry in the target's renames in signweave.yaml.";

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    [InlineData("dotnet")]
    public void Records_With_The_Same_Simple_Name_Collide(string target)
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id, string Name); }",
            "namespace B.Contracts { public sealed record Item(Guid Key, bool Flag); }",
            ("A.Contracts.Item", "B.Contracts.Item")));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'A.Contracts.Item' and 'B.Contracts.Item' would both be emitted as 'Item'. "
            + "Rename one of them with " + Hint,
            ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Enum_And_Record_With_The_Same_Simple_Name_Collide(string target)
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public enum Status { Active, Inactive } }",
            "namespace B.Contracts { public sealed record Status(string Code); }",
            ("A.Contracts.Status", "B.Contracts.Status")));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Contains("'A.Contracts.Status' and 'B.Contracts.Status' would both be emitted as 'Status'", ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void Generic_And_NonGeneric_Types_With_The_Same_Name_Collide_For_The_TypeScript_Family(string target)
    {
        // TypeScript has no overloading by arity: `Page<T>` and `Page` are one identifier.
        var compilation = CompilationFixture.Build(GenericAndNonGenericPage);

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'A.Contracts.Page<T>' and 'B.Contracts.Page' would both be emitted as 'Page'. "
            + "Rename one of them with " + Hint,
            ex.Message);
    }

    [Fact]
    public void Generic_And_NonGeneric_Types_With_The_Same_Name_Coexist_For_DotNet()
    {
        // C# overloads type names by arity, so `Page<T>` and `Page` compile side by side.
        var compilation = CompilationFixture.Build(GenericAndNonGenericPage);

        var model = Extract(compilation, "dotnet");

        Assert.Contains(model.Types, t => t.Id.Value == "A.Contracts.Page<T>");
        Assert.Contains(model.Types, t => t.Id.Value == "B.Contracts.Page");
    }

    [Fact]
    public void Generic_Types_With_The_Same_Name_And_Arity_Collide_For_DotNet()
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Page<T>(List<T> Items); }",
            "namespace B.Contracts { public sealed record Page<TItem>(List<TItem> Rows); }",
            ("A.Contracts.Page<int>", "B.Contracts.Page<string>")));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "dotnet"));

        Assert.Contains("'A.Contracts.Page<T>' and 'B.Contracts.Page<TItem>' would both be emitted as 'Page<>'", ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Nested_Types_With_The_Same_Name_Collide(string target)
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace Shop { public static class Orders { public sealed record Filter(string Status); } }",
            "namespace Shop { public static class Users { public sealed record Filter(string Email); } }",
            ("Shop.Orders.Filter", "Shop.Users.Filter")));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Contains("'Shop.Orders.Filter' and 'Shop.Users.Filter' would both be emitted as 'Filter'", ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void Dto_Named_ApiError_In_A_Rest_Signature_Collides_With_The_Generated_Import(string target)
    {
        var compilation = CompilationFixture.Build(SingleDtoController("ApiError"));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'Test.Contracts.ApiError' would be emitted as 'ApiError', "
            + "which clashes with the generator-owned 'ApiError' imported into rest-client.ts. "
            + "Rename it with " + Hint,
            ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void Dto_Named_RequestOptions_In_A_Rest_Signature_Collides_With_The_Per_Call_Options(string target)
    {
        // #219: every REST method names RequestOptions, so rest-client.ts imports it.
        var compilation = CompilationFixture.Build(SingleDtoController("RequestOptions"));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'Test.Contracts.RequestOptions' would be emitted as 'RequestOptions', "
            + "which clashes with the generator-owned 'RequestOptions' that every REST method takes as its last parameter. "
            + "Rename it with " + Hint,
            ex.Message);
    }

    [Fact]
    public void Dto_Named_RequestOptions_Is_Fine_For_DotNet()
    {
        var compilation = CompilationFixture.Build(SingleDtoController("RequestOptions"));

        Assert.Contains(Extract(compilation, "dotnet").Types, t => t.Name == "RequestOptions");
    }

    [Fact]
    public void Dto_Named_ApiError_Is_Fine_For_DotNet()
    {
        var compilation = CompilationFixture.Build(SingleDtoController("ApiError"));

        var model = Extract(compilation, "dotnet");

        Assert.Contains(model.Types, t => t.Name == "ApiError");
    }

    [Fact]
    public void Dto_Named_ApiError_Only_Nested_In_Another_Dto_Is_Not_Imported_And_Does_Not_Collide()
    {
        // rest-client.ts only imports the types named directly in a REST signature; a nested
        // `ApiError` stays inside schema.ts, where nothing else declares that name.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test.Contracts
            {
                public sealed record ApiError(string Code);
                public sealed record Envelope(ApiError? Error);
            }

            namespace Test.Api
            {
                [ApiController, Route("api/things")]
                public sealed class ThingsController : ControllerBase
                {
                    [HttpGet] public ActionResult<Test.Contracts.Envelope> Get() => default!;
                }
            }
            """);

        var model = Extract(compilation, "typescript");

        Assert.Contains(model.Types, t => t.Name == "ApiError");
    }

    [Theory]
    [InlineData("typescript", "Unsubscribe", "the generator-owned 'Unsubscribe' declared in hub-client.ts")]
    [InlineData("typescript", "HubConnection", "'HubConnection' imported into hub-client.ts from @microsoft/signalr")]
    [InlineData("dotnet", "HubConnection", "'Microsoft.AspNetCore.SignalR.Client.HubConnection', imported alongside the contracts into Hubs/HubClients.cs")]
    [InlineData("dotnet", "RetryContext", "'Microsoft.AspNetCore.SignalR.Client.RetryContext', imported alongside the contracts into Hubs/HubClients.cs")]
    public void Dto_In_A_Hub_Signature_Collides_With_Names_Imported_Into_The_Hub_Client(string target, string dtoName, string clash)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.SignalR;

            namespace Test.Contracts
            {
                public sealed record {{dtoName}}(string Value);
            }

            namespace Test.Hubs
            {
                public interface IChatClient { Task Received(Test.Contracts.{{dtoName}} payload); }
                public sealed class ChatHub : Hub<IChatClient> { }
            }
            """);

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'Test.Contracts.{dtoName}' would be emitted as '{dtoName}', "
            + $"which clashes with {clash}. Rename it with " + Hint,
            ex.Message);
    }

    [Fact]
    public void Dto_Named_Like_A_SignalR_Client_Type_Is_Fine_For_DotNet_When_Only_Used_By_Rest()
    {
        var compilation = CompilationFixture.Build(SingleDtoController("RetryContext"));

        var model = Extract(compilation, "dotnet");

        Assert.Contains(model.Types, t => t.Name == "RetryContext");
    }

    [Theory]
    [InlineData("DateOnly")]
    [InlineData("TimeOnly")]
    public void Dto_Named_Like_A_Generated_Global_Using_Alias_Collides_For_DotNet(string dtoName)
    {
        var compilation = CompilationFixture.Build(SingleDtoController(dtoName));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "dotnet"));

        Assert.Contains(
            $"'Test.Contracts.{dtoName}' would be emitted as '{dtoName}', which clashes with the generator-owned "
            + $"global using alias '{dtoName}' in Internal/GlobalUsings.cs.",
            ex.Message);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void ClientRename_Resolves_A_Collision(string target)
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id, string Name); }",
            "namespace B.Contracts { [SignWeave.ClientRename(\"BItem\")] public sealed record Item(Guid Key, bool Flag); }",
            ("A.Contracts.Item", "B.Contracts.Item")));

        var model = Extract(compilation, target);

        Assert.Contains(model.Types, t => t.Id.Value == "A.Contracts.Item" && t.Name == "Item");
        Assert.Contains(model.Types, t => t.Id.Value == "B.Contracts.Item" && t.Name == "BItem");
    }

    [Fact]
    public void Target_Scoped_ClientRename_Resolves_A_Collision_Only_For_The_Named_Target()
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id, string Name); }",
            "namespace B.Contracts { [SignWeave.ClientRename(\"BItem\", Targets = new[] { \"typescript\" })] public sealed record Item(Guid Key, bool Flag); }",
            ("A.Contracts.Item", "B.Contracts.Item")));

        var model = Extract(compilation, "typescript");
        Assert.Contains(model.Types, t => t.Name == "BItem");

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "dotnet"));
        Assert.Contains("for target 'dotnet': 'A.Contracts.Item' and 'B.Contracts.Item' would both be emitted as 'Item'", ex.Message);
    }

    [Fact]
    public void ClientRename_Onto_An_Existing_Name_Is_Itself_A_Collision()
    {
        // Renames are applied before the check, so renaming *into* a clash is reported too.
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id); }",
            "namespace B.Contracts { [SignWeave.ClientRename(\"Item\")] public sealed record Entry(Guid Key); }",
            ("A.Contracts.Item", "B.Contracts.Entry")));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));

        Assert.Contains("'A.Contracts.Item' and 'B.Contracts.Entry' would both be emitted as 'Item'", ex.Message);
    }

    [Fact]
    public void Type_Excluded_For_The_Target_Does_Not_Take_Part()
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id, string Name); }",
            "namespace B.Contracts { [SignWeave.ClientExclude(Targets = new[] { \"dotnet\" })] public sealed record Item(Guid Key, bool Flag); }",
            ("A.Contracts.Item", "B.Contracts.Item")));

        var model = Extract(compilation, "dotnet");
        Assert.Single(model.Types, t => t.Name == "Item");

        Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));
    }

    [Fact]
    public void Type_Excluded_By_Config_Does_Not_Take_Part()
    {
        var compilation = CompilationFixture.Build(ContractsPlusControllers(
            "namespace A.Contracts { public sealed record Item(int Id, string Name); }",
            "namespace B.Contracts { public sealed record Item(Guid Key, bool Flag); }",
            ("A.Contracts.Item", "B.Contracts.Item")));
        var config = new SignWeaveConfig
        {
            Targets = [new TargetConfig { Name = "typescript", Exclude = ["B.Contracts.**"] }],
        };

        var model = Extract(compilation, "typescript", config);

        Assert.Single(model.Types, t => t.Name == "Item");
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Polymorphic_Base_And_Its_Union_Are_One_Emitted_Name(string target)
    {
        var compilation = CompilationFixture.Build("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;

            namespace Test.Contracts
            {
                [JsonPolymorphic]
                [JsonDerivedType(typeof(Circle), "circle")]
                [JsonDerivedType(typeof(Square), "square")]
                public abstract record Shape;
                public sealed record Circle(double Radius) : Shape;
                public sealed record Square(double Side) : Shape;
            }

            namespace Test.Api
            {
                [ApiController, Route("api/shapes")]
                public sealed class ShapesController : ControllerBase
                {
                    [HttpGet] public ActionResult<Test.Contracts.Shape> Get() => default!;
                }
            }
            """);

        var model = Extract(compilation, target);

        Assert.Contains(model.Types, t => t is UnionType && t.Name == "Shape");
        Assert.Contains(model.Types, t => t is RecordType && t.Name == "Shape");
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Controllers_With_The_Same_Class_Name_Collide(string target)
    {
        var compilation = CompilationFixture.Build(TwoItemsControllers(renameSecond: false));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Client name collision for target '{target}': controllers 'X.Api.ItemsController' and 'Y.Api.ItemsController' would both be emitted as 'ItemsClient'. "
            + "Rename one of them with " + Hint,
            ex.Message);
    }

    [Fact]
    public void ClientRename_On_A_Controller_Resolves_A_Client_Collision()
    {
        var compilation = CompilationFixture.Build(TwoItemsControllers(renameSecond: true));

        var model = Extract(compilation, "typescript");

        Assert.Equal(["Items", "LegacyItems"], model.Rest.Select(r => r.Name));
    }

    [Fact]
    public void Hubs_With_The_Same_Class_Name_Collide()
    {
        var compilation = CompilationFixture.Build("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.SignalR;

            namespace X.Hubs
            {
                public interface IChatClient { Task Ping(); }
                public sealed class ChatHub : Hub<IChatClient> { }
            }

            namespace Y.Hubs
            {
                public interface IChatClient { Task Pong(); }
                public sealed class ChatHub : Hub<IChatClient> { }
            }
            """);

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));

        Assert.Equal(
            "Hub client name collision for target 'typescript': hubs 'X.Hubs.ChatHub' and 'Y.Hubs.ChatHub' would both be emitted as 'ChatHubClient'. "
            + "Rename one of them with " + Hint,
            ex.Message);
    }

    [Fact]
    public void Every_Collision_Is_Reported_In_One_Exception_Sorted_By_Emitted_Name()
    {
        // The issue's repro: three colliding pairs plus a controller-name clash.
        var compilation = CompilationFixture.Build("""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;

            namespace A.Contracts { public record Item(int Id, string Name); public enum Status { Active, Inactive } public record Page<T>(List<T> Items, int Total); }
            namespace B.Contracts { public record Item(Guid Key, bool Flag); public record Status(string Code); public record Page(int Number); }

            namespace A.Api
            {
                [ApiController, Route("api/a")]
                public class ThingsController : ControllerBase
                {
                    [HttpGet("item")]   public A.Contracts.Item GetItem() => new(1, "x");
                    [HttpGet("status")] public A.Contracts.Status GetStatus() => A.Contracts.Status.Active;
                    [HttpGet("page")]   public A.Contracts.Page<A.Contracts.Item> GetPage() => new([], 0);
                }
            }
            namespace B.Api
            {
                [ApiController, Route("api/b")]
                public class ThingsController : ControllerBase
                {
                    [HttpGet("item")]   public B.Contracts.Item GetItem() => new(Guid.Empty, true);
                    [HttpGet("status")] public B.Contracts.Status GetStatus() => new("x");
                    [HttpGet("page")]   public B.Contracts.Page GetPage() => new(1);
                }
            }
            """);

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));

        var lines = ex.Message.Split('\n');
        Assert.Equal("Found 4 output-name collisions:", lines[0]);
        Assert.Equal(5, lines.Length);
        Assert.StartsWith("  - Type name collision for target 'typescript': 'A.Contracts.Item' and 'B.Contracts.Item'", lines[1]);
        Assert.StartsWith("  - Type name collision for target 'typescript': 'A.Contracts.Page<T>' and 'B.Contracts.Page'", lines[2]);
        Assert.StartsWith("  - Type name collision for target 'typescript': 'A.Contracts.Status' and 'B.Contracts.Status'", lines[3]);
        Assert.StartsWith("  - Client name collision for target 'typescript': controllers 'A.Api.ThingsController' and 'B.Api.ThingsController'", lines[4]);
    }

    [Fact]
    public void Target_Outside_The_Known_Adapters_Gets_The_Strictest_Rules()
    {
        // ExtractionOptions.Target defaults to "default". Such a model may feed any adapter, so
        // the name-only (TypeScript) key applies: `Page<T>` and `Page` collide.
        var compilation = CompilationFixture.Build(GenericAndNonGenericPage);

        var ex = Assert.Throws<ExtractionException>(() => SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
        }));

        Assert.Contains("for target 'default': 'A.Contracts.Page<T>' and 'B.Contracts.Page' would both be emitted as 'Page'", ex.Message);
    }

    [Theory]
    [InlineData("ApiError", "the generator-owned 'ApiError' imported into rest-client.ts")]
    [InlineData("DateOnly", "the generator-owned global using alias 'DateOnly' in Internal/GlobalUsings.cs")]
    public void Target_Outside_The_Known_Adapters_Checks_Every_Adapters_Reserved_Names(string dtoName, string clash)
    {
        var compilation = CompilationFixture.Build(SingleDtoController(dtoName));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "default"));

        Assert.Contains($"which clashes with {clash}.", ex.Message);
    }

    private const string GenericAndNonGenericPage = """
        using System.Collections.Generic;
        using Microsoft.AspNetCore.Mvc;

        namespace A.Contracts { public sealed record Page<T>(List<T> Items, int Total); }
        namespace B.Contracts { public sealed record Page(int Number); }

        namespace Test.Api
        {
            [ApiController, Route("api/pages")]
            public sealed class PagesController : ControllerBase
            {
                [HttpGet("a")] public ActionResult<A.Contracts.Page<int>> GetA() => default!;
                [HttpGet("b")] public ActionResult<B.Contracts.Page> GetB() => default!;
            }
        }
        """;

    /// <summary>
    /// Two contract snippets plus one controller that returns each of the given types from its own action.
    /// </summary>
    private static string ContractsPlusControllers(string firstContracts, string secondContracts, (string First, string Second) returnTypes) => $$"""
        using System;
        using System.Collections.Generic;
        using Microsoft.AspNetCore.Mvc;

        {{firstContracts}}
        {{secondContracts}}

        namespace Test.Api
        {
            [ApiController, Route("api/things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet("first")] public ActionResult<{{returnTypes.First}}> GetFirst() => default!;
                [HttpGet("second")] public ActionResult<{{returnTypes.Second}}> GetSecond() => default!;
            }
        }
        """;

    private static string SingleDtoController(string dtoName) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Test.Contracts
        {
            public sealed record {{dtoName}}(string Code);
        }

        namespace Test.Api
        {
            [ApiController, Route("api/things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet] public ActionResult<Test.Contracts.{{dtoName}}> Get() => default!;
            }
        }
        """;

    private static string TwoItemsControllers(bool renameSecond) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace X.Api
        {
            [ApiController, Route("api/x/items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Count() => 0;
            }
        }

        namespace Y.Api
        {
            {{(renameSecond ? "[SignWeave.ClientRename(\"LegacyItems\")]" : "")}}
            [ApiController, Route("api/y/items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Count() => 0;
            }
        }
        """;

    // ── The request shape of a type with two shapes (ADR 0033) ──

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void The_Input_Type_Of_A_Type_With_Two_Shapes_Collides_With_A_Type_Of_That_Name(string target)
    {
        var ex = Assert.Throws<ExtractionException>(() => Extract(CompilationFixture.Build(CustomerAndCustomerInput()), target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'Test.Customer' (its request shape) and 'Test.CustomerInput' would both be emitted as 'CustomerInput'. "
            + "Rename one of them with " + Hint,
            ex.Message);
    }

    [Fact]
    public void The_Net_Target_Has_No_Input_Type_That_Could_Collide()
        => Assert.Contains(Extract(CompilationFixture.Build(CustomerAndCustomerInput()), "dotnet").Types, t => t.Name == "CustomerInput");

    [Fact]
    public void A_Type_With_One_Shape_Has_No_Input_Type_That_Could_Collide()
    {
        // Without the computed member the customer is the same either way.
        var model = Extract(CompilationFixture.Build(CustomerAndCustomerInput(computed: "")), "typescript");

        Assert.Equal(["Customer", "CustomerInput"], model.Types.Select(t => t.Name));
    }

    [Fact]
    public void Renaming_The_Type_Renames_Its_Input_Type_And_Resolves_The_Collision()
    {
        var model = Extract(CompilationFixture.Build(CustomerAndCustomerInput(attribute: "[SignWeave.ClientRename(\"Buyer\")]")), "typescript");

        Assert.Equal(["Buyer", "CustomerInput"], model.Types.Select(t => t.Name));
    }

    [Fact]
    public void A_Target_Without_A_Known_Adapter_Gets_The_Input_Type_Rule_Too()
        => Assert.Contains(
            "'Test.Customer' (its request shape) and 'Test.CustomerInput' would both be emitted as 'CustomerInput'",
            Assert.Throws<ExtractionException>(() => Extract(CompilationFixture.Build(CustomerAndCustomerInput()), "default")).Message);

    [Fact]
    public void A_Record_That_Is_Only_A_Base_Takes_No_Name_In_The_TypeScript_Family()
    {
        // TypeScript flattens the base into the records derived from it and emits nothing for it,
        // neither `Entity` nor `EntityInput`; the .NET client has a record for it.
        const string source = """
            using Microsoft.AspNetCore.Mvc;

            namespace A
            {
                public abstract class Entity { public int Id { get; set; } public string Label => ""; }
                public sealed class Product : Entity { public required string Name { get; set; } }
            }

            namespace B
            {
                public sealed record Entity(string Code);
                public sealed record EntityInput(string Code);
            }

            namespace Test
            {
                [ApiController, Route("products")]
                public sealed class ProductsController : ControllerBase
                {
                    [HttpPut] public ActionResult<A.Product> Replace(A.Product product) => throw null!;
                    [HttpPost] public ActionResult<B.Entity> Create(B.EntityInput input) => throw null!;
                }
            }
            """;

        var model = Extract(CompilationFixture.Build(source), "typescript");
        Assert.Equal(["A.Entity", "A.Product", "B.Entity", "B.EntityInput"], model.Types.Select(t => t.Id.Value));

        var ex = Assert.Throws<ExtractionException>(() => Extract(CompilationFixture.Build(source), "dotnet"));
        Assert.Contains("'A.Entity' and 'B.Entity' would both be emitted as 'Entity'", ex.Message);
    }

    private static string CustomerAndCustomerInput(string computed = "public string Display => Name;", string attribute = "") => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Test
        {
            {{attribute}}
            public sealed class Customer
            {
                public required string Name { get; set; }
                {{computed}}
            }

            public sealed record CustomerInput(string Name);

            [ApiController, Route("customers")]
            public sealed class CustomersController : ControllerBase
            {
                [HttpPut] public ActionResult<Customer> Replace(Customer customer) => throw null!;
                [HttpPost] public ActionResult<Customer> Create(CustomerInput input) => throw null!;
            }
        }
        """;

    private static Model Extract(Microsoft.CodeAnalysis.Compilation compilation, string target, SignWeaveConfig? config = null)
        => SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config),
        }).Model;
}
