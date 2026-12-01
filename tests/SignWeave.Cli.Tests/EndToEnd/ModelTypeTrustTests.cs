using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #260, against real project folders: a type the model reads that the backend's compilation
/// cannot resolve fails the run with SW9004, wherever the model meets it (a member's type, a base
/// type, an interface, a type argument, an attribute and its <c>typeof</c> arguments). What the
/// model never reaches is not checked, so a healthy backend whose libraries keep a dependency to
/// themselves generates. A referenced project in a language the run does not read is a warning.
/// </summary>
public sealed class ModelTypeTrustTests : IDisposable
{
    private readonly BackendFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task A_Library_That_Uses_A_Dependency_Of_Its_Own_Only_Internally_Is_Healthy()
    {
        // Api → App → Infra, and the backend does not get Infra: it switches transitive project
        // references off, and App keeps Infra to itself. Only App's internals use it.
        _folder.Library("Infra");
        _folder.Write("Infra/Store.cs", "namespace Infra;\n\npublic class Store { public int Count { get; set; } }\n");
        _folder.Library("Hidden");
        _folder.Write("Hidden/Secret.cs", "namespace Hidden;\n\npublic class Secret { public string Value { get; set; } = \"\"; }\n");
        _folder.Library("App", BackendFolder.ProjectReference("Infra") + BackendFolder.ProjectReference("Hidden", "PrivateAssets=\"all\""));
        _folder.Write("App/Service.cs", """
            namespace App;

            public class ItemDto { public string Name { get; set; } = ""; }

            internal sealed class Repository
            {
                internal Infra.Store Load() => new();
                internal Hidden.Secret Secret() => new();
            }

            public static class Items
            {
                public static ItemDto Get() => new() { Name = new Repository().Load().Count + new Repository().Secret().Value };
            }
            """);
        var api = _folder.Api(BackendFolder.ProjectReference("App"), "<DisableTransitiveProjectReferences>true</DisableTransitiveProjectReferences>");
        _folder.Write("Api/ItemsController.cs", """
            using Microsoft.AspNetCore.Mvc;

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<App.ItemDto> Get() => App.Items.Get();
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Equal("", stderr);
        Assert.Contains("export interface ItemDto {", _folder.Schema, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Package_Type_A_Library_Keeps_To_Itself_In_A_Dto_Member_Is_The_Any_Type_As_Before()
    {
        // The library's package does not flow to the backend (PrivateAssets), and a DTO member has
        // one of its types. A package type is never generated, resolved or not: SW4002.
        _folder.Library("Lib", """<PackageReference Include="Humanizer.Core" Version="2.14.1" PrivateAssets="all" />""");
        _folder.Write("Lib/Base.cs", "namespace Lib;\n\npublic class Base { public Humanizer.LetterCasing Casing { get; set; } public string Name { get; set; } = \"\"; }\n");
        var api = _folder.Api(BackendFolder.ProjectReference("Lib"));
        _folder.Write("Api/ItemsController.cs", """
            using Microsoft.AspNetCore.Mvc;

            public sealed class ItemDto : Lib.Base { public int Own { get; set; } }

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<ItemDto> Get() => new ItemDto();
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW4002: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Humanizer.LetterCasing", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("SW9004", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Base_Type_From_A_Package_The_Backend_Cannot_Resolve_Fails_The_Run()
    {
        // The inherited members of a base type would be lost: that position fails, also for a package's type.
        _folder.Library("Lib", """<PackageReference Include="Newtonsoft.Json" Version="13.0.3" PrivateAssets="all" />""");
        _folder.Write("Lib/Bag.cs", "namespace Lib;\n\npublic class Bag : Newtonsoft.Json.Linq.JObject { public string Label { get; set; } = \"\"; }\n");
        var api = _folder.Api(BackendFolder.ProjectReference("Lib"));
        _folder.Write("Api/BagsController.cs", """
            using Microsoft.AspNetCore.Mvc;

            [ApiController, Route("bags")]
            public sealed class BagsController : ControllerBase
            {
                [HttpGet] public ActionResult<Lib.Bag> Get() => Ok();
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 3, stderr);
        Assert.Contains("error SW9004: Lib.Bag: ", stderr, StringComparison.Ordinal);
        Assert.Contains("base type", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Compiler_Error_In_A_Project_That_Does_Not_Reference_The_Unread_Project_Fails_The_Run()
    {
        // The F# project explains errors only in the projects that reference it.
        WriteFsLib();
        _folder.Library("Other");
        _folder.Write("Other/Other.cs", "namespace Other;\n\npublic static class Values { public static int Get() => Undeclared; }\n");
        var api = _folder.Api("""<ProjectReference Include="..\FsLib\FsLib.fsproj" />""" + BackendFolder.ProjectReference("Other"));
        _folder.Write("Api/ItemsController.cs", """
            using Microsoft.AspNetCore.Mvc;

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => Other.Values.Get();
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 3, stderr);
        Assert.Contains("error SW9003: Other.csproj: ", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("member", "public Lib2.Part Part { get; set; } = new();", "", "Lib1.Dto")]
    [InlineData("generic-argument", "public System.Collections.Generic.List<Lib2.Part> Parts { get; set; } = new();", "", "Lib1.Dto")]
    [InlineData("interface", "public int Id { get; set; }", " : Lib2.IHasId", "Lib1.Dto")]
    public async Task A_Type_The_Model_Reads_That_The_Backend_Cannot_Resolve_Fails_The_Run(string what, string member, string bases, string subject)
    {
        // Api → Lib1 → Lib2, with Lib1 restored and the backend not: the backend sees Lib1 only.
        var api = Chain(
            lib1: $"namespace Lib1;\n\npublic class Dto{bases} {{ {member} }}\n",
            lib2: "namespace Lib2;\n\npublic class Part { public int Size { get; set; } }\n\npublic interface IHasId { int Id { get; } }\n",
            action: "public ActionResult<Lib1.Dto> Get() => Ok();");
        await _folder.RestoreAsync(_folder.PathOf("Lib1/Lib1.csproj"));

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 3, what + ":\n" + stderr);
        Assert.Contains($"error SW9004: {subject}: ", stderr, StringComparison.Ordinal);
        Assert.Contains("'Lib2'", stderr, StringComparison.Ordinal);
        Assert.Contains("dotnet restore", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("SW9003", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_folder.OutDir));

        await _folder.RestoreAsync(api);
        (exit, _, stderr) = await _folder.GenerateAsync(api);
        Assert.True(exit == 0, stderr);
    }

    [Fact]
    public async Task A_Converter_Named_Only_In_An_Attribute_That_The_Backend_Cannot_Resolve_Fails_The_Run()
    {
        // The enum's wire format comes from a converter of Lib2, named in an attribute of Lib1:
        // without it the client would type the enum as numbers.
        var api = Chain(
            lib1: """
                using System.Text.Json.Serialization;

                namespace Lib1;

                [JsonConverter(typeof(Lib2.CamelEnums))]
                public enum Color { DarkRed, LightBlue }

                public class Dto { public Color Color { get; set; } }
                """,
            lib2: """
                using System.Text.Json;
                using System.Text.Json.Serialization;

                namespace Lib2;

                public sealed class CamelEnums : JsonStringEnumConverter
                {
                    public CamelEnums() : base(JsonNamingPolicy.CamelCase) { }
                }
                """,
            action: "public ActionResult<Lib1.Dto> Get() => Ok();");
        await _folder.RestoreAsync(_folder.PathOf("Lib1/Lib1.csproj"));

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 3, stderr);
        Assert.Contains("error SW9004: Lib1.Color: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Lib2.CamelEnums", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_folder.OutDir));

        await _folder.RestoreAsync(api);
        (exit, _, stderr) = await _folder.GenerateAsync(api);
        Assert.True(exit == 0, stderr);
        Assert.Contains("\"darkRed\" | \"lightBlue\"", _folder.Schema, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_Attribute_Whose_Class_The_Backend_Cannot_Resolve_Fails_The_Run()
    {
        var api = Chain(
            lib1: "namespace Lib1;\n\n[Lib2.Camel]\npublic enum Color { DarkRed, LightBlue }\n\npublic class Dto { public Color Color { get; set; } }\n",
            lib2: """
                using System.Text.Json.Serialization;

                namespace Lib2;

                public sealed class CamelAttribute : JsonConverterAttribute
                {
                    public CamelAttribute() : base(typeof(JsonStringEnumConverter)) { }
                }
                """,
            action: "public ActionResult<Lib1.Dto> Get() => Ok();");
        await _folder.RestoreAsync(_folder.PathOf("Lib1/Lib1.csproj"));

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 3, stderr);
        Assert.Contains("error SW9004: Lib1.Color: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Lib2.CamelAttribute", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Referenced_Project_In_Another_Language_Is_A_Warning_And_Its_Types_Are_Unknown()
    {
        WriteFsLib();
        var api = _folder.Api("""<ProjectReference Include="..\FsLib\FsLib.fsproj" />""");
        _folder.Write("Api/ItemsController.cs", """
            using Microsoft.AspNetCore.Mvc;

            public sealed class ItemDto { public FsLib.FsDto? Fs { get; set; } public int Count { get; set; } }

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<ItemDto> Get() => new ItemDto();
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW9009: FsLib.fsproj: ", stderr, StringComparison.Ordinal);
        Assert.Contains("warning SW4002: ItemDto.Fs: ", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("error SW", stderr, StringComparison.Ordinal);
        Assert.Contains("count: number;", _folder.Schema, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Referenced_Project_Without_Sources_Is_A_Warning()
    {
        _folder.Library("Shop", """<FrameworkReference Include="Microsoft.AspNetCore.App" />""");
        _folder.Write("Shop/OrdersController.cs", """
            using Microsoft.AspNetCore.Mvc;

            namespace Shop;

            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Count() => 1;
            }
            """);
        var api = _folder.Api(BackendFolder.ProjectReference("Shop"));
        await _folder.RestoreAsync(api);
        var (exit, _, stderr) = await _folder.GenerateAsync(api);
        Assert.True(exit == 0, stderr);
        Assert.DoesNotContain("SW9010", stderr, StringComparison.Ordinal);

        // A project with content only (shared settings) is legitimate, a partial checkout is not;
        // the two cannot be told apart, so it is said and the run goes on.
        File.Delete(_folder.PathOf("Shop/OrdersController.cs"));
        (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW9010: Shop.csproj: ", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compiler_Errors_Are_Listed_Up_To_Five_In_English_With_The_Debug_Configuration_Named()
    {
        var broken = string.Concat(Enumerable.Range(1, 7).Select(i => $"public class Broken{i} {{ int x = ; }}\n"));
        var api = _folder.Api();
        _folder.Write("Api/Broken.cs", broken);
        await _folder.RestoreAsync(api);
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, api);

        var (exit, _, stderr) = await _folder.GenerateAsync(relative);

        Assert.Equal(3, exit);
        Assert.True(
            stderr.Contains("error SW9003: Api.csproj: 7 compiler error(s): Broken.cs(1,32): CS1525: Invalid expression term ';'", StringComparison.Ordinal),
            stderr);
        Assert.Contains("Broken.cs(5,32)", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Broken.cs(6,32)", stderr, StringComparison.Ordinal);
        Assert.Contains("; and 2 more.", stderr, StringComparison.Ordinal);
        Assert.Contains("Debug", stderr, StringComparison.Ordinal);
        Assert.Contains($"dotnet build \"{relative}\"", stderr, StringComparison.Ordinal);
    }

    private void WriteFsLib()
    {
        _folder.Write("FsLib/FsLib.fsproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Lib.fs" />
              </ItemGroup>
            </Project>
            """);
        _folder.Write("FsLib/Lib.fs", "namespace FsLib\n\ntype FsDto() =\n    member val Name = \"\" with get, set\n");
    }

    /// <summary>Api → Lib1 → Lib2; nothing restored. The action is the one of the backend's controller.</summary>
    private string Chain(string lib1, string lib2, string action)
    {
        _folder.Library("Lib2");
        _folder.Write("Lib2/Lib2.cs", lib2);
        _folder.Library("Lib1", BackendFolder.ProjectReference("Lib2"));
        _folder.Write("Lib1/Lib1.cs", lib1);
        var api = _folder.Api(BackendFolder.ProjectReference("Lib1"));
        _folder.Write("Api/ThingsController.cs", $$"""
            using Microsoft.AspNetCore.Mvc;

            [ApiController, Route("things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet] {{action}}
            }
            """);
        return api;
    }
}
