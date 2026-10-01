using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #122, ADR 0022: extraction runs for a consumer; its config block filters, its adapter decides
/// adapter-wide behaviour, and [Client*] Targets strings that name nothing known are SW5003.
/// </summary>
public sealed class ConsumerExtractionTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;
        namespace Test.Api
        {
            [ApiController, Route("public")]
            public sealed class PublicController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
                [HttpGet("vue-only"), ClientExclude(Targets = new[] { "dotnet" })] public ActionResult<int> VueOnly() => 1;
                [HttpGet("no-vue"), ClientExclude(Targets = new[] { "vue" })] public ActionResult<int> NoVue() => 1;
                [HttpGet("typo"), ClientExclude(Targets = new[] { "TypeScript" })] public ActionResult<int> Typo() => 1;
                [HttpGet("nobody"), ClientExclude(Targets = new[] { "public-web" })] public ActionResult<int> Nobody() => 1;
                [HttpGet("admin-hidden"), ClientExclude(Targets = new[] { "admin" })] public ActionResult<int> AdminHidden() => 1;
            }
        }
        namespace Test.Api.Admin
        {
            [ApiController, Route("admin")]
            public sealed class UsersController : ControllerBase
            {
                [HttpGet] public ActionResult<int> List() => 1;
            }
        }
        """;

    private static readonly SignWeaveConfig Config = ConfigLoader.Parse("""
        targets:
          - name: web
            adapter: vue
            exclude: ["Test.Api.Admin.**"]
          - name: admin
            adapter: vue
        """);

    private static ExtractionResult Extract(string consumer)
    {
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = consumer,
            Config = Config,
        });
    }

    [Fact]
    public void Two_Consumers_Of_One_Adapter_Get_Their_Own_Surface()
    {
        var web = Extract("web");
        var admin = Extract("admin");

        Assert.Equal(["Public"], web.Model.Rest.Select(r => r.Name));
        Assert.Equal(["Public", "Users"], admin.Model.Rest.Select(r => r.Name).Order());
    }

    [Fact]
    public void Consumer_Names_Match_Only_Their_Consumer_And_Adapter_Ids_Match_The_Family()
    {
        var web = Extract("web").Model.Rest.Single(r => r.Name == "Public").Operations.Select(o => o.Name).ToList();
        var admin = Extract("admin").Model.Rest.Single(r => r.Name == "Public").Operations.Select(o => o.Name).ToList();

        Assert.Contains("VueOnly", web);          // excluded for "dotnet" only
        Assert.DoesNotContain("NoVue", web);      // "vue" matches every Vue consumer
        Assert.DoesNotContain("NoVue", admin);
        Assert.Contains("AdminHidden", web);      // excluded for the "admin" consumer only
        Assert.DoesNotContain("AdminHidden", admin);
    }

    [Fact]
    public void Targets_Strings_That_Name_Nothing_Known_Are_Reported()
    {
        var diagnostics = Extract("web").Diagnostics.Where(d => d.Code == "SW5003").ToList();

        var typo = Assert.Single(diagnostics, d => d.Message.Contains("'TypeScript'", StringComparison.Ordinal));
        Assert.Equal("Test.Api.PublicController.Typo()", typo.Subject);
        Assert.Contains("Did you mean 'typescript'?", typo.Message);
        Assert.Single(diagnostics, d => d.Message.Contains("'public-web'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("'admin'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("'dotnet'", StringComparison.Ordinal));
    }

    [Fact]
    public void Collision_Rules_Follow_The_Adapter_Not_The_Consumer_Name()
    {
        // A contract named DateOnly clashes only with the .NET client's global using alias.
        const string source = """
            using Microsoft.AspNetCore.Mvc;
            namespace Test.Api
            {
                public sealed record DateOnly(int Day);
                [ApiController, Route("d")]
                public sealed class DaysController : ControllerBase
                {
                    [HttpGet] public ActionResult<DateOnly> Get() => default!;
                }
            }
            """;
        var config = ConfigLoader.Parse("targets:\n  - name: web\n    adapter: vue\n  - name: mod\n    adapter: dotnet\n");
        ExtractionResult Run(string consumer) => SymbolExtractor.ExtractFromCompilation(CompilationFixture.Build(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = consumer,
            Config = config,
        });

        Assert.Single(Run("web").Model.Rest);
        var ex = Assert.Throws<ExtractionException>(() => Run("mod"));
        Assert.Contains("target 'mod'", ex.Message);
    }
}
