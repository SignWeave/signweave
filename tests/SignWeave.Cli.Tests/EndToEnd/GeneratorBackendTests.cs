using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #260, against real project folders: a healthy backend is never rejected because of a source
/// generator the run cannot load (Razor's, or one built for a newer compiler than the run's).
/// The compiler errors such a generator explains are a warning (SW9008), and the run goes on;
/// what else makes a backend unreadable still fails it.
/// </summary>
public sealed class GeneratorBackendTests : IDisposable
{
    private readonly BackendFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task A_Backend_With_Razor_Components_And_Views_Generates()
    {
        var api = RazorApi();
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("export interface PageDto {\n    title: string;\n}", _folder.Schema, StringComparison.Ordinal);
        // Where the SDK's Razor generator needs a newer compiler than the run has, the errors it
        // explains are a warning; nothing else is reported.
        Assert.All(Lines(stderr), line => Assert.StartsWith("warning SW9008: Api.csproj: ", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Backend_That_References_A_Razor_Class_Library_Generates()
    {
        _folder.Library("Widgets", sdk: "Microsoft.NET.Sdk.Razor", items: """<SupportedPlatform Include="browser" /><FrameworkReference Include="Microsoft.AspNetCore.App" />""");
        _folder.Write("Widgets/_Imports.razor", "@using Microsoft.AspNetCore.Components\n");
        _folder.Write("Widgets/Badge.razor", "<span>@Text</span>\n@code { [Parameter] public string Text { get; set; } = \"\"; }\n");
        var api = _folder.Api(BackendFolder.ProjectReference("Widgets"), program: "builder.Services.AddRazorComponents();", razor: true);
        _folder.Write("Api/PageController.cs", """
            using Microsoft.AspNetCore.Mvc;

            namespace Api;

            public sealed class PageDto { public string Title { get; set; } = ""; }

            [ApiController, Route("page")]
            public sealed class PageController : ControllerBase
            {
                [HttpGet] public ActionResult<PageDto> Get() => new PageDto { Title = typeof(Widgets.Badge).Name };
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("export interface PageDto {", _folder.Schema, StringComparison.Ordinal);
        Assert.All(Lines(stderr), line => Assert.StartsWith("warning SW9008: Api.csproj: ", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Generator_Built_For_A_Newer_Compiler_Is_A_Warning_And_The_Run_Goes_On()
    {
        // A generator that references a newer Microsoft.CodeAnalysis than the run's cannot be
        // loaded; the member it generates is then unknown to the run, and the code that uses it
        // does not compile there.
        var api = await GeneratorApiAsync();
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW9008: Api.csproj: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Generators.dll", stderr, StringComparison.Ordinal);
        Assert.Contains("FromGenerator", stderr, StringComparison.Ordinal);
        Assert.Contains("export interface GeneratedDto {\n    own: number;\n}", _folder.Schema, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_Compiler_Error_Next_To_A_Generator_The_Run_Cannot_Load_Is_Listed_In_The_Warning()
    {
        // What generated code provides is unbounded: a constructor, an override, an overload, a
        // conversion. While the generator is missing, no compiler error can be told from its
        // missing output, so none of them fails the run; the warning lists them, a real one too.
        var api = await GeneratorApiAsync(generated: """
            namespace Api
            {
                public partial class AutoCtor { public AutoCtor(int x) { X = x; } }
                public partial class AbstractImpl { public override string Name() => "n"; }
                public partial class Overloads { public static int M(string s) => s.Length; }
                public partial struct Money { public static implicit operator Money(int v) => new Money { V = v }; }
                public partial class Required { public Required() { } }
                public partial class GeneratedDto { public int FromGenerator { get; set; } }
            }
            """);
        _folder.Write("Api/Uses.cs", """
            namespace Api;

            public partial class AutoCtor { public int X { get; } }
            public abstract class AbstractBase { public abstract string Name(); }
            public partial class AbstractImpl : AbstractBase { }
            public partial class Overloads { public static int M(int i) => i; }
            public partial struct Money { public int V; }
            public partial class Required { public Required(int a) { } }

            public static class Uses
            {
                public static int All()
                {
                    var a = new AutoCtor(1);
                    var o = Overloads.M("s");
                    Money m = 5;
                    var r = new Required();
                    return a.X + o + m.V + new AbstractImpl().Name().Length + r.GetHashCode();
                }

                public static int Typo() => Undeclared;
            }
            """);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW9008: Api.csproj: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Generators.dll", stderr, StringComparison.Ordinal);
        Assert.Contains("newer compiler", stderr, StringComparison.Ordinal);
        Assert.Contains("CS1729", stderr, StringComparison.Ordinal);
        Assert.Contains("cannot be told apart", stderr, StringComparison.Ordinal);
        Assert.Contains("dotnet build", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Release", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("error SW", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Generator_Project_That_Is_Restored_But_Not_Built_Is_A_Warning_That_Says_To_Build_It()
    {
        // The generator itself would load, but its assembly does not exist before a build.
        var api = await GeneratorApiAsync(compiler: "5.9.0", build: false);
        await _folder.RestoreAsync(api);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW9008: Api.csproj: ", stderr, StringComparison.Ordinal);
        Assert.Contains("Generators.dll", stderr, StringComparison.Ordinal);
        Assert.Contains("does not exist", stderr, StringComparison.Ordinal);
        Assert.Contains("build the solution once", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("error SW", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Backend_With_A_Generator_The_Run_Cannot_Load_Is_Still_Rejected_When_It_Is_Not_Restored()
    {
        var api = await GeneratorApiAsync();

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        Assert.Equal(3, exit);
        Assert.Contains("error SW9003: Api.csproj: ", stderr, StringComparison.Ordinal);
        Assert.Contains("dotnet restore", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_folder.OutDir));
    }

    [Fact]
    public async Task A_Razor_Backend_That_Is_Not_Restored_Is_Rejected()
    {
        // The DTO's base type is in a project two references away, which the backend sees only
        // after a restore.
        _folder.Library("Base");
        _folder.Write("Base/Entity.cs", "namespace Base;\n\npublic abstract class Entity { public int Id { get; set; } }\n");
        _folder.Library("Models", BackendFolder.ProjectReference("Base"));
        _folder.Write("Models/NoteDto.cs", "namespace Models;\n\npublic sealed class NoteDto : Base.Entity { public string Text { get; set; } = \"\"; }\n");
        var api = RazorApi(BackendFolder.ProjectReference("Models"));
        _folder.Write("Api/NotesController.cs", """
            using Microsoft.AspNetCore.Mvc;

            namespace Api;

            [ApiController, Route("notes")]
            public sealed class NotesController : ControllerBase
            {
                [HttpGet] public ActionResult<Models.NoteDto> Get() => Ok();
            }
            """);

        var (exit, _, stderr) = await _folder.GenerateAsync(api);

        // Where the Razor generator loads, the backend compiles and the DTO's base type does not
        // resolve (SW9004); where it does not, the backend's compiler errors stay errors, because
        // a project is not restored (SW9003). Either says to restore.
        Assert.Equal(3, exit);
        Assert.Matches("error SW9004: Models.NoteDto: |error SW9003: Api.csproj: ", stderr);
        Assert.Contains("dotnet restore", stderr, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_folder.OutDir));
    }

    private static IEnumerable<string> Lines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A web project with a Razor component, a view, and a controller that names both.</summary>
    private string RazorApi(string items = "")
    {
        var api = _folder.Api(items, program: "builder.Services.AddControllersWithViews();\nbuilder.Services.AddRazorComponents();", razor: true);
        _folder.Write("Api/Components/_Imports.razor", "@using Microsoft.AspNetCore.Components\n@using Microsoft.AspNetCore.Components.Web\n");
        _folder.Write("Api/Components/Hello.razor", "<h1>Hello @Name</h1>\n@code { [Parameter] public string Name { get; set; } = \"\"; }\n");
        _folder.Write("Api/Views/Home/Index.cshtml", "@model string\n<p>@Model</p>\n");
        _folder.Write("Api/PageController.cs", """
            using Microsoft.AspNetCore.Mvc;

            namespace Api;

            public sealed class PageDto { public string Title { get; set; } = ""; }

            [ApiController, Route("page")]
            public sealed class PageController : ControllerBase
            {
                [HttpGet] public ActionResult<PageDto> Get()
                    => new PageDto { Title = typeof(Api.Components.Hello).Name + typeof(AspNetCoreGeneratedDocument.Views_Home_Index).Name };
            }
            """);
        return api;
    }

    /// <summary>
    /// A backend with a generator of its own, a project reference as an analyzer, by default built
    /// against a Microsoft.CodeAnalysis newer than the run's. The backend is not restored.
    /// </summary>
    private async Task<string> GeneratorApiAsync(
        string compiler = "5.12.0",
        bool build = true,
        string generated = "namespace Api { public partial class GeneratedDto { public int FromGenerator { get; set; } } }")
    {
        _folder.Write("Generators/Generators.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
                <EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>
                <IsRoslynComponent>true</IsRoslynComponent>
                <NoWarn>$(NoWarn);RS1035;RS1036;NU1701</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="{compiler}" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        _folder.Write("Generators/MemberGenerator.cs", """
            using Microsoft.CodeAnalysis;

            namespace Generators
            {
                [Generator]
                public sealed class MemberGenerator : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context)
                        => context.RegisterPostInitializationOutput(c => c.AddSource("Generated.g.cs", Source.Text));
                }
            }
            """);
        _folder.Write("Generators/Source.cs", "namespace Generators\n{\n    internal static class Source\n    {\n        public const string Text = @\"" + generated.Replace("\"", "\"\"", StringComparison.Ordinal) + "\";\n    }\n}\n");
        if (build)
            await _folder.BuildAsync(_folder.PathOf("Generators/Generators.csproj"));

        var api = _folder.Api(BackendFolder.ProjectReference("Generators", """OutputItemType="Analyzer" ReferenceOutputAssembly="false" """));
        _folder.Write("Api/GeneratedController.cs", """
            using Microsoft.AspNetCore.Mvc;

            namespace Api;

            public partial class GeneratedDto { public int Own { get; set; } }

            [ApiController, Route("generated")]
            public sealed class GeneratedController : ControllerBase
            {
                [HttpGet] public ActionResult<GeneratedDto> Get() => new GeneratedDto { Own = 1, FromGenerator = 2 };
            }
            """);
        return api;
    }
}
