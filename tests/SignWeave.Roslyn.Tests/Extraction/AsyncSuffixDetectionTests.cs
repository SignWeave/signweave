using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #380, ADR 0001 (addendum): <c>MvcOptions.SuppressAsyncSuffixInActionNames</c> is read where the
/// startup code of the backend, or of a project it references, sets it for certain, and
/// <c>SW2040</c> names the key where it may set it. What the switch does on the server is pinned by
/// <c>RouteTokenRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class AsyncSuffixDetectionTests
{
    private const string Key = "routeOptions.suppressAsyncSuffixInActionNames";

    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Hosting;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Microsoft.Extensions.Options;

        """;

    private const string Controller = """
        [ApiController, Route("lanterns/[action]")]
        public sealed class LanternsController : ControllerBase
        {
            [HttpGet] public Task<int> CountAsync() => Task.FromResult(1);
        }
        """;

    private static ExtractionResult Extract(string source, string? library = null, string? yaml = null, bool program = false)
    {
        var compilation = library is null
            ? CompilationFixture.Build(Usings + source)
            : CompilationFixture.BuildWithProjectReference(Usings + library, Usings + source);
        if (program)
            compilation = compilation.WithOptions(compilation.Options.WithOutputKind(OutputKind.ConsoleApplication));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    /// <summary>A backend with a startup class whose <c>ConfigureServices</c> has the statements.</summary>
    private static ExtractionResult ExtractStartup(string setup, string types = "", string? library = null, string? yaml = null, string? controller = null)
        => Extract($$"""
            namespace Test;

            public class Startup
            {
                private readonly bool flag = DateTime.Now.Hour > 3;

                public void ConfigureServices(IServiceCollection services)
                {
                    {{setup}}
                }

                private static void Keep(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false;
            }

            public static class Extensions
            {
                public static IServiceCollection AddApi(this IServiceCollection services)
                {
                    services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);
                    return services;
                }

                public static IServiceCollection AddApiWith(this IServiceCollection services, Action<MvcOptions> configure)
                {
                    services.AddControllers(configure);
                    return services;
                }
            }

            public sealed class KeepSetup : IConfigureOptions<MvcOptions>
            {
                public void Configure(MvcOptions options) => options.EnableEndpointRouting = true;
            }

            {{types}}

            {{controller ?? Controller}}
            """, library, yaml);

    private static string PathOf(ExtractionResult result)
    {
        var resource = result.Model.Rest.Single();
        return resource.Operations.Single().Path;
    }

    private static IEnumerable<string> Warnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2040").Select(d => d.Subject);

    private static void Keeps(ExtractionResult result)
    {
        Assert.Equal("/lanterns/CountAsync", PathOf(result));
        Assert.Empty(Warnings(result));
    }

    private static void LeavesOut(ExtractionResult result)
    {
        Assert.Equal("/lanterns/Count", PathOf(result));
        Assert.Empty(Warnings(result));
    }

    private static void IsInDoubt(ExtractionResult result)
    {
        Assert.Equal("/lanterns/Count", PathOf(result));
        Assert.Equal([Key], Warnings(result));
    }

    [Theory]
    [InlineData("services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers(o => { o.EnableEndpointRouting = true; o.SuppressAsyncSuffixInActionNames = false; });")]
    [InlineData("services.AddControllersWithViews(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddMvc(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddMvcCore(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers().AddMvcOptions(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers(); services.Configure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.PostConfigure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.Configure<MvcOptions>(\"\", o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.Configure<MvcOptions>(Options.DefaultName, o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddOptions<MvcOptions>().Configure(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddOptions<MvcOptions>().Configure<IConfiguration>((o, c) => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers(Keep);")]
    [InlineData("services.AddControllers(o => Keep(o));")]
    [InlineData("services.AddApi();")]
    [InlineData("Extensions.AddApi(services);")]
    [InlineData("void Local() => services.AddApi(); Local();")]
    [InlineData("const bool Keep = false; services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = Keep);")]
    [InlineData("services.ConfigureOptions<Setup>();")]
    [InlineData("services.AddSingleton<IConfigureOptions<MvcOptions>, Setup>();")]
    [InlineData("services.AddSingleton<IConfigureOptions<MvcOptions>>(_ => new Setup());")]
    public void The_Suffix_Stays_Where_The_Startup_Code_Keeps_It(string setup)
        => Keeps(ExtractStartup(setup, types: setup.Contains("Setup", StringComparison.Ordinal) ? """
            public sealed class Setup : IConfigureOptions<MvcOptions>
            {
                public void Configure(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false;
            }
            """ : ""));

    [Theory]
    [InlineData("services.AddControllers();")]
    [InlineData("services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = true);")]
    // Whatever decides about it, it has the default either way.
    [InlineData("if (flag) services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = true);")]
    // Configured in a way that is not followed, and nothing in the source mentions the switch.
    [InlineData("services.ConfigureOptions<KeepSetup>(); if (flag) services.AddControllers(o => o.EnableEndpointRouting = false);")]
    [InlineData("services.AddApiWith(o => o.EnableEndpointRouting = false);")]
    // Options of another name are not those MVC uses.
    [InlineData("services.Configure<MvcOptions>(\"other\", o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddOptions<MvcOptions>(\"other\").Configure(o => o.SuppressAsyncSuffixInActionNames = false);")]
    public void Without_A_False_The_Name_Has_No_Suffix_And_Nothing_Warns(string setup) => LeavesOut(ExtractStartup(setup));

    [Theory]
    [InlineData("if (flag) services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers(o => { if (flag) o.SuppressAsyncSuffixInActionNames = false; });")]
    [InlineData("services.AddControllers(o => { if (flag) return; o.SuppressAsyncSuffixInActionNames = false; });")]
    [InlineData("if (flag) return; services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = flag);")]
    [InlineData("services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false); services.PostConfigure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = true);")]
    [InlineData("if (flag) services.AddApi();")]
    [InlineData("services.AddApiWith(o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("Action<MvcOptions> configure = o => o.SuppressAsyncSuffixInActionNames = false; services.AddControllers(configure);")]
    [InlineData("services.Configure<MvcOptions>(DateTime.Now.ToString(), o => o.SuppressAsyncSuffixInActionNames = false);")]
    [InlineData("var options = new MvcOptions { SuppressAsyncSuffixInActionNames = false };")]
    public void Where_The_Startup_Code_May_Keep_It_The_Default_Stays_And_A_Warning_Names_The_Key(string setup) => IsInDoubt(ExtractStartup(setup));

    [Fact]
    public void A_Method_Nobody_Calls_Says_Nothing()
        => LeavesOut(ExtractStartup("services.AddControllers();"));

    [Fact]
    public void A_Referenced_Project_Counts_Where_The_Startup_Code_Calls_It()
    {
        const string Library = """
            namespace Platform;

            public static class Setup
            {
                public static IServiceCollection AddPlatform(this IServiceCollection services)
                {
                    services.AddControllers(Keep);
                    return services;
                }

                private static void Keep(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false;
            }
            """;

        Keeps(ExtractStartup("Platform.Setup.AddPlatform(services);", library: Library));
        LeavesOut(ExtractStartup("services.AddControllers();", library: Library));
        IsInDoubt(ExtractStartup("if (flag) Platform.Setup.AddPlatform(services);", library: Library));
    }

    [Fact]
    public void An_Options_Class_Counts_Where_The_Startup_Code_Registers_It()
    {
        const string Library = """
            namespace Platform;

            public sealed class KeepSuffix : IConfigureOptions<MvcOptions>
            {
                public void Configure(MvcOptions options) => options.SuppressAsyncSuffixInActionNames = false;
            }

            public static class Setup
            {
                public static IServiceCollection AddKeepSuffix(this IServiceCollection services) => services.ConfigureOptions<KeepSuffix>();
            }
            """;

        Keeps(ExtractStartup("services.AddControllers(); Platform.Setup.AddKeepSuffix(services);", library: Library));
        // Only a method nobody calls registers it.
        LeavesOut(ExtractStartup("services.AddControllers();", library: Library));
        IsInDoubt(ExtractStartup("services.AddControllers(); if (flag) Platform.Setup.AddKeepSuffix(services);", library: Library));
        // Where the object goes is not followed.
        IsInDoubt(ExtractStartup("services.AddControllers(); var setup = new Platform.KeepSuffix(); services.AddSingleton<IConfigureOptions<MvcOptions>>(setup);", library: Library));
    }

    [Theory]
    // Where the program is left before the statement, there is no server.
    [InlineData("try { Add(builder.Services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false)); } catch (Exception e) { Console.WriteLine(e); }", true)]
    [InlineData("if (args.Length > 3) return; builder.Services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);", true)]
    [InlineData("try { Helper(builder.Services); } finally { Console.WriteLine(); }", true)]
    // A server without it.
    [InlineData("try { Console.WriteLine(); } catch (Exception) { builder.Services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false); }", false)]
    [InlineData("try { Guarded(builder.Services); } finally { Console.WriteLine(); }", false)]
    public void A_Try_And_An_Early_Return_In_The_Program_Are_No_Doubt(string main, bool keeps)
    {
        var result = Extract($$"""
            namespace Test;

            public static class Program
            {
                public static void Main(string[] args)
                {
                    var builder = WebApplication.CreateBuilder(args);
                    {{main}}
                }

                private static void Add(IMvcBuilder mvc) { }
                private static void Helper(IServiceCollection services) => services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);
                private static void Guarded(IServiceCollection services)
                {
                    try { services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false); } catch (Exception) { }
                }
            }

            {{Controller}}
            """, program: true);
        if (keeps)
            Keeps(result);
        else
            IsInDoubt(result);
    }

    [Fact]
    public void A_Controller_The_Target_Leaves_Out_Is_No_Reason_To_Warn()
        => Assert.DoesNotContain(
            ExtractStartup("if (flag) services.AddApi();", yaml: "targets:\n  - name: typescript\n    output: out\n    exclude: [\"Test.LanternsController\"]\n").Diagnostics,
            d => d.Code == "SW2040");

    [Fact]
    public void A_Startup_Method_Of_One_Environment_Leaves_It_In_Doubt()
        => IsInDoubt(ExtractStartup("services.AddControllers(); } public void ConfigureProductionServices(IServiceCollection services) { services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);"));

    [Fact]
    public void A_Module_Behind_An_Interface_Leaves_It_In_Doubt()
        => IsInDoubt(ExtractStartup("foreach (var module in new IModule[] { new ApiModule() }) module.Register(services);", types: """
            public interface IModule { void Register(IServiceCollection services); }
            public sealed class ApiModule : IModule
            {
                public void Register(IServiceCollection services) => services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);
            }
            """));

    [Fact]
    public void A_Program_With_Main_And_A_Host_Builder_Is_Read()
        => Keeps(Extract($$"""
            namespace Test;

            public static class Program
            {
                public static IHost Build(string[] args) => Host.CreateDefaultBuilder(args)
                    .ConfigureWebHostDefaults(web => web.ConfigureServices((_, services) => services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false)))
                    .Build();
            }

            {{Controller}}
            """));

    [Fact]
    public void The_Key_Wins_And_Ends_The_Warning()
    {
        const string Doubtful = "if (flag) services.AddControllers(o => o.SuppressAsyncSuffixInActionNames = false);";
        Keeps(ExtractStartup(Doubtful, yaml: $"routeOptions:\n  suppressAsyncSuffixInActionNames: false\n"));
        LeavesOut(ExtractStartup(Doubtful, yaml: $"routeOptions:\n  suppressAsyncSuffixInActionNames: true\n"));
        LeavesOut(ExtractStartup("services.AddApi();", yaml: $"routeOptions:\n  suppressAsyncSuffixInActionNames: true\n"));
        // Another key of the block leaves it to the source.
        Assert.Equal("/lanterns/countasync", PathOf(ExtractStartup("services.AddApi();", yaml: "routeOptions:\n  lowercaseUrls: true\n")));
    }

    [Theory]
    [InlineData("[HttpGet, ActionName(\"all\")] public Task<int> CountAsync() => Task.FromResult(1);")]
    [InlineData("[HttpGet] public int Count() => 1;")]
    [InlineData("[HttpGet(\"/lanterns\")] public Task<int> CountAsync() => Task.FromResult(1);")]
    public void Nothing_Warns_Where_No_Path_Depends_On_It(string action)
        => Assert.Empty(Warnings(ExtractStartup("if (flag) services.AddApi();", controller: $$"""
            [ApiController, Route("lanterns/[action]")]
            public sealed class LanternsController : ControllerBase
            {
                {{action}}
            }
            """)));

    [Fact]
    public void A_Token_In_The_Actions_Own_Route_Depends_On_It_Too()
        => Assert.Equal([Key], Warnings(ExtractStartup("if (flag) services.AddApi();", controller: """
            [ApiController, Route("lanterns")]
            public sealed class LanternsController : ControllerBase
            {
                [HttpGet("{id}/[Action]")] public Task<int> CountAsync(int id) => Task.FromResult(id);
            }
            """)));
}
