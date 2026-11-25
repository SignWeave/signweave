using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #64: the path a hub's <c>MapHub</c> call maps it at, for the .NET façade. Where the hub is
/// served is pinned by <c>HubRouteRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class HubRouteTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        public interface INone { }
        [HubReceiver(typeof(INone))]
        public class XHub : Hub { public Task Ping() => Task.CompletedTask; }

        """;

    [Theory]
    [InlineData("""app.MapHub<XHub>("/a/b");""", "/a/b")]
    [InlineData("""app.MapHub<XHub>("a/b/");""", "/a/b")]
    [InlineData("""app.MapHub<XHub>("/a", o => { });""", "/a")]
    [InlineData("""app.MapHub<XHub>(pattern: "/a", configureOptions: o => { });""", "/a")]
    [InlineData("""app.MapHub<XHub>(P.Const);""", "/p/const")]
    [InlineData("""app.MapHub<XHub>(P.Root + "/sum");""", "/p/sum")]
    [InlineData("""app.MapHub<XHub>(nameof(XHub));""", "/XHub")]
    [InlineData("""HubEndpointRouteBuilderExtensions.MapHub<XHub>(app, "/static");""", "/static")]
    [InlineData("""app.MapGroup("/g").MapHub<XHub>("/x");""", "/g/x")]
    [InlineData("""app.MapGroup("/g").WithMetadata("m").MapGroup(P.Root).MapHub<XHub>("x");""", "/g/p/x")]
    [InlineData("""var g = app.MapGroup("g"); var h = g.MapGroup("/h/"); h.MapHub<XHub>("/x");""", "/g/h/x")]
    [InlineData("""app.UseEndpoints(endpoints => endpoints.MapHub<XHub>("/ue"));""", "/ue")]
    [InlineData("""app.MapAll();""", "/helper")]
    [InlineData("""app.MapGroup("/outer").MapAll();""", "/outer/helper")]
    [InlineData("""H.MapPlain(app.MapGroup("/plain"));""", "/plain/x")]
    public void A_Path_That_Is_A_Constant_Behind_Constant_Groups_Is_Read(string mapping, string path)
    {
        var result = Extract(mapping);

        Assert.Equal(path, Assert.Single(result.Model.Hubs).RoutePath);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW3007" or "SW3008");
    }

    [Theory]
    [InlineData("""app.MapHub<XHub>(P.ReadOnly);""", "the pattern P.ReadOnly is no constant")]
    [InlineData("""var n = "x"; app.MapHub<XHub>($"/{n}");""", "is no constant")]
    [InlineData("""app.MapHub<XHub>("/{tenant}/x");""", "has a route parameter")]
    [InlineData("""app.MapGroup(P.ReadOnly).MapHub<XHub>("/x");""", "the prefix of the route group")]
    [InlineData("""H.Group.MapHub<XHub>("/x");""", "is not read")]
    public void A_Path_That_Cannot_Be_Read_Is_Null_With_SW3007(string mapping, string why)
    {
        var result = Extract(mapping, mapUnused: mapping.Contains("Unused", StringComparison.Ordinal));

        Assert.Null(Assert.Single(result.Model.Hubs).RoutePath);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3007");
        Assert.Equal("XHub", warning.Subject);
        Assert.Contains(why, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_MapHub_In_A_Method_Nobody_Calls_Maps_Nothing()
    {
        var result = Extract("""H.Unused(app);""", mapUnused: true);

        Assert.Equal("/hubs/x", Assert.Single(result.Model.Hubs).RoutePath);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW3008" && d.Subject == "XHub");
    }

    [Theory]
    [InlineData("""app.MapApi().MapHub<XHub>("/x");""", "/api/x")]
    [InlineData("""app.Map("/branch", b => b.UseEndpoints(e => e.MapHub<XHub>("/x")));""", "/branch/x")]
    [InlineData("""app.UseEndpoints(e => e.MapGroup("/g").MapHub<XHub>("/x"));""", "/g/x")]
    public void A_Group_From_A_Helper_And_A_Branch_Add_Their_Prefixes(string mapping, string path)
    {
        var result = Extract(mapping);

        Assert.Equal(path, Assert.Single(result.Model.Hubs).RoutePath);
    }

    [Theory]
    [InlineData("""var g = app.MapGroup("/a"); g = app.MapGroup("/b"); g.MapHub<XHub>("/x");""", "is assigned more than once")]
    [InlineData("""app.MapWhen(c => true, b => b.UseEndpoints(e => e.MapHub<XHub>("/x")));""", "is a parameter of a lambda")]
    [InlineData("""app.MapOdd().MapHub<XHub>("/x");""", "whose body is not one returned expression")]
    public void A_Builder_That_Cannot_Be_Read_Soundly_Is_SW3007(string mapping, string why)
    {
        var result = Extract(mapping);

        Assert.Null(Assert.Single(result.Model.Hubs).RoutePath);
        Assert.Contains(why, Assert.Single(result.Diagnostics, d => d.Code == "SW3007").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_Mappings_At_Different_Paths_Are_SW3009()
    {
        var result = Extract("""app.MapHub<XHub>("/one"); app.MapHub<XHub>("/two");""");

        Assert.Equal("/one", Assert.Single(result.Model.Hubs).RoutePath);
        Assert.Contains("'/one', '/two'", Assert.Single(result.Diagnostics, d => d.Code == "SW3009").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Of_Two_Mappings_The_First_Readable_One_Counts()
    {
        var result = Extract("""app.MapHub<XHub>(P.ReadOnly); app.MapHub<XHub>("/second"); app.MapHub<XHub>("/third");""");

        Assert.Equal("/second", Assert.Single(result.Model.Hubs).RoutePath);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is "SW3007" or "SW3008");
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void The_TypeScript_Family_Gets_SW3007_And_SW3009_As_Its_Entry_Point_Resolves_The_Url(string target)
    {
        var unread = Extract("app.MapHub<XHub>(P.ReadOnly);", target: target);
        Assert.Null(Assert.Single(unread.Model.Hubs).RoutePath);
        Assert.Contains("The generated client has no URL for the hub", Assert.Single(unread.Diagnostics, d => d.Code == "SW3007").Message, StringComparison.Ordinal);

        var twice = Extract("""app.MapHub<XHub>("/one"); app.MapHub<XHub>("/two");""", target: target);
        Assert.Contains("the generated client connects to '/one'", Assert.Single(twice.Diagnostics, d => d.Code == "SW3009").Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dotnet", true)]
    [InlineData("typescript", true)]
    [InlineData("vue", true)]
    [InlineData("react", true)]
    public void A_Hub_Without_A_MapHub_Call_Is_Assumed_At_Hubs_Name_With_SW3008_For_Every_Target(string target, bool reported)
    {
        var result = Extract("", target: target);

        Assert.Equal("/hubs/x", Assert.Single(result.Model.Hubs).RoutePath);
        Assert.Equal(reported, result.Diagnostics.Any(d => d.Code == "SW3008" && d.Subject == "XHub"));
        // #88: the TypeScript entry point resolves the URL as the .NET façade does; the text names neither alone.
        Assert.Contains("so the generated client assumes the hub at '/hubs/x'", result.Diagnostics.Single(d => d.Code == "SW3008").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Constant_Of_A_Referenced_Project_Is_Read()
    {
        var library = CompilationFixture.Build("namespace Lib; public static class LibRoutes { public const string Path = \"/lib/x\"; }", "Lib");
        var backend = CompilationFixture.Build(Usings + """
            public static class Startup { public static void Map(WebApplication app) => app.MapHub<XHub>(Lib.LibRoutes.Path); }
            """).AddReferences(library.ToMetadataReference());
        Assert.Empty(backend.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var result = SymbolExtractor.ExtractFromCompilation(backend, Options("dotnet"));

        Assert.Equal("/lib/x", Assert.Single(result.Model.Hubs).RoutePath);
    }

    private static ExtractionResult Extract(string mapping, string target = "dotnet", bool mapUnused = false)
    {
        var compilation = CompilationFixture.Build(Usings + $$"""
            public static class P
            {
                public const string Root = "/p";
                public const string Const = Root + "/const";
                public static readonly string ReadOnly = "/p/readonly";
            }

            public static class H
            {
                public static RouteGroupBuilder Group = null!;
                public static void Unused(IEndpointRouteBuilder endpoints) { }
                public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder endpoints) => endpoints.MapGroup("/api");
                public static RouteGroupBuilder MapOdd(this IEndpointRouteBuilder endpoints) { if (endpoints is null) return null!; return endpoints.MapGroup("/odd"); }
                {{(mapping.Contains("MapAll", StringComparison.Ordinal) ? "public static void MapAll(this IEndpointRouteBuilder endpoints) => endpoints.MapHub<XHub>(\"/helper\");" : "")}}
                {{(mapping.Contains("MapPlain", StringComparison.Ordinal) ? "public static void MapPlain(IEndpointRouteBuilder endpoints) => endpoints.MapHub<XHub>(\"/x\");" : "")}}
                {{(mapUnused ? "public static void Never(IEndpointRouteBuilder endpoints) => endpoints.MapHub<XHub>(\"/never\");" : "")}}
            }

            public static class Startup
            {
                public static void Map(WebApplication app)
                {
                    {{mapping}}
                }
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, Options(target));
    }

    private static ExtractionOptions Options(string target) => new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Test",
        Target = target,
    };
}
