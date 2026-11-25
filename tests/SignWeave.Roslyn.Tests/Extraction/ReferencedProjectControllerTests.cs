using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #259: a controller declared in a project the backend references is served by ASP.NET Core,
/// whose default application parts are the referenced assemblies that reference MVC (pinned for a
/// hosted backend by <c>ReferencedControllersHostingTests</c> of the CLI tests). With its source
/// at hand (a project reference) it is generated like one of the backend's, with the usual
/// filters; one that only metadata declares (a package, a DLL) is SW2032; application parts
/// changed in code (<c>ConfigureApplicationPartManager</c>) are not read, which SW2033 says.
/// </summary>
public sealed class ReferencedProjectControllerTests
{
    private const string Library = """
        using Microsoft.AspNetCore.Mvc;

        namespace Lib;

        /// <summary>An item of the library.</summary>
        public sealed record LibraryItem(int Id, string Name);

        [ApiController, Route("library/items")]
        public sealed class LibraryItemsController : ControllerBase
        {
            [HttpGet] public ActionResult<LibraryItem> Get() => new LibraryItem(1, "one");
        }

        public abstract class LibraryControllerBase : ControllerBase { }
        """;

    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Test;

        public sealed record Own(int Id);

        [ApiController, Route("own")]
        public sealed class OwnController : ControllerBase
        {
            [HttpGet] public ActionResult<Own> Get() => new Own(1);
        }
        """;

    private static ExtractionResult Extract(Compilation compilation, string target = "typescript", string? yaml = null)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(yaml is null ? null : ConfigLoader.Parse(yaml)),
        });
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_Controller_Of_A_Referenced_Project_Is_Generated_With_Its_Types(string target)
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference(Library, Backend, "Lib"), target);

        Assert.Equal(["LibraryItems", "Own"], result.Model.Rest.Select(r => r.Name));
        var library = result.Model.Rest.Single(r => r.Name == "LibraryItems");
        Assert.Equal("library/items", (library.RoutePrefix + Assert.Single(library.Operations).Path).Trim('/'));
        Assert.Equal(["Lib.LibraryItem", "Test.Own"], result.Model.Types.Select(t => t.Id.Value).Order(StringComparer.Ordinal));
        Assert.Equal("An item of the library.", result.Model.Types.Single(t => t.Id.Value == "Lib.LibraryItem").XmlDoc);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2032" or "SW2033");
    }

    [Fact]
    public void The_Filters_Apply_As_To_A_Controller_Of_The_Backend()
    {
        var result = Extract(
            CompilationFixture.BuildWithProjectReference(Library, Backend, "Lib"),
            yaml: "targets:\n  - name: typescript\n    exclude: [\"Lib.**\"]\n");

        Assert.Equal(["Own"], result.Model.Rest.Select(r => r.Name));
        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Lib.LibraryItem");
    }

    [Fact]
    public void A_Controller_Named_Like_One_Of_The_Backend_Is_A_Name_Collision_With_The_Way_Out()
    {
        var compilation = CompilationFixture.BuildWithProjectReference(Library, """
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            [ApiController, Route("items")]
            public sealed class LibraryItemsController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
            }
            """, "Lib");

        var failure = Assert.Throws<ExtractionException>(() => Extract(compilation));

        Assert.Contains("'Lib.LibraryItemsController' and 'Test.LibraryItemsController' would both be emitted as 'LibraryItemsClient'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'Lib.LibraryItemsController' is of the referenced project 'Lib': leave it out with the target's exclude (\"Lib.LibraryItemsController\"), or rename one of them with [ClientRename", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_Controller_Without_Source_Is_Named_By_SW2032(string target)
    {
        // An assembly that is referenced as metadata: a package, or a DLL.
        var (_, backend) = CompilationFixture.BuildWithReference(Library, Backend, "Lib");

        var result = Extract(backend, target);

        Assert.Equal(["Own"], result.Model.Rest.Select(r => r.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2032");
        Assert.Equal("Lib.LibraryItemsController", warning.Subject);
        Assert.Equal(
            "Controller 'Lib.LibraryItemsController' is declared in 'Lib', which references MVC, so ASP.NET Core serves it as an application part by default; "
            + "its source is not part of the backend's projects (a package or a DLL), so no client has it. Reference the project that declares it instead of its "
            + "package or DLL, or call it with an HTTP client of your own; accept the warning in a baseline where the application removes the part.",
            warning.Message);
    }

    [Fact]
    public void Application_Parts_Changed_In_Code_Are_Not_Read_And_Said_So()
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference(Library, """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            [ApiController, Route("own")]
            public sealed class OwnController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().ConfigureApplicationPartManager(parts => parts.ApplicationParts.Clear());
            }
            """, "Lib"));

        Assert.Equal(["LibraryItems", "Own"], result.Model.Rest.Select(r => r.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2033");
        Assert.Equal("Lib", warning.Subject);
        Assert.Equal(
            "The backend changes its application parts with ConfigureApplicationPartManager, which is not read, and the controllers of the referenced project 'Lib' are generated as ASP.NET Core serves them by default: Lib.LibraryItemsController. "
            + "If the application removes the project's part, leave them out with the target's exclude (\"Lib.**\"); otherwise accept the warning in a baseline.",
            warning.Message);
    }

    [Fact]
    public void Without_Parts_Changed_In_Code_And_Without_A_Referenced_Controller_Nothing_Is_Said()
    {
        var result = Extract(CompilationFixture.BuildWithProjectReference("namespace Lib; public sealed record Only(int Id);", Backend, "Lib"));

        Assert.Equal(["Own"], result.Model.Rest.Select(r => r.Name));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW2032" or "SW2033");
    }
}
