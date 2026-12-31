using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Config;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #361, ADR 0001 (addendum): <c>RouteOptions.LowercaseUrls</c> is read where the backend sets it
/// with a constant, and <c>SW2039</c> names <c>routeOptions.lowercaseUrls</c> where the options are
/// configured by code that cannot be read. What the switch does on the server is pinned by
/// <c>RouteOptionsRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RouteOptionsDetectionTests
{
    private static ExtractionResult Extract(string setup = "", string? yaml = null, string types = "", bool controller = true)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Options;

            namespace Test;

            public static class Startup
            {
                // Called by convention, as ASP.NET Core calls a Startup class's ConfigureServices.
                public static void ConfigureServices(IServiceCollection services, IConfiguration configuration, bool flag)
                {
                    {{setup}}
                }

                internal static void Lower(RouteOptions options) => options.LowercaseUrls = true;
                private static Action<RouteOptions> Create() => throw null!;
            }

            public static class Extensions
            {
                public static IServiceCollection AddQuiet(this IServiceCollection services) => services.Configure<RouteOptions>(o => o.LowercaseUrls = false);
                public static IServiceCollection AddLower(this IServiceCollection services) => services.Configure<RouteOptions>(o => o.LowercaseUrls = true);
            }

            public sealed class LowerSetup : IConfigureOptions<RouteOptions>
            {
                public void Configure(RouteOptions options) => options.LowercaseUrls = true;
            }

            {{types}}

            {{(controller ? """
            [ApiController, Route("Api/[controller]")]
            public sealed class SignalsController : ControllerBase
            {
                [HttpGet("{Id}/Beacons")] public int[] Beacons(int id) => [id];
            }
            """ : "")}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(yaml is null ? null : ConfigLoader.Parse(yaml)),
        });
    }

    /// <summary>
    /// #361: whether a call is reached is asked only of a call that configures the options. Asked
    /// of every call, the answer walked the whole source once per method, and a large backend was
    /// never done: 16000 methods nobody calls, each with a call, take minutes that way.
    /// </summary>
    [Fact]
    public void A_Large_Backend_Is_Read_In_Time()
    {
        var methods = string.Concat(Enumerable.Range(0, 16000).Select(i => $"    public static string M{i}(int value) => value.ToString(); "));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = Extract("services.AddRouting(o => o.LowercaseUrls = true);", types: "public static class Many { " + methods + " }");

        watch.Stop();
        Assert.Equal(Lower, Path(result));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed.TotalSeconds:n0} s");
    }

    /// <summary>
    /// #431: a call is bound only where what is written can name an options class. A call is bound
    /// with the whole body it is in, and the migrations of a database alone can be several hundred
    /// thousand calls: a large backend took twice as long.
    /// </summary>
    [Fact]
    public void Only_A_Call_That_Can_Name_An_Options_Class_Is_Bound()
    {
        var compilation = CompilationFixture.Build("""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Options;

            public sealed class Setup : IConfigureOptions<RouteOptions> { public void Configure(RouteOptions options) { } }
            public sealed class Store { }

            public sealed class Entity
            {
                public Entity Owns(string name, Action<Entity> build) => this;
                public Entity Property<T>(string name) => this;
                public Entity HasMaxLength(int length) => this;
            }

            public static class Container
            {
                public static void RegisterInstance<T>(T instance) { }
                public static void Decorate<T>(T instance) { }
            }

            public static class Code
            {
                public static void Migrate(Entity model, List<Setup> list)
                {
                    model.Owns("Order", b => { b.Property<DateTime>("At"); b.Property<string>("Name").HasMaxLength(9); b.Property<Store>("Store"); });
                    list.Add(new Setup());
                }

                public static void Register(IServiceCollection services, IConfigureOptions<RouteOptions> setup)
                {
                    services.AddSingleton<Store>();
                    services.Configure<Store>(_ => { });
                    services.AddSingleton<IConfigureOptions<RouteOptions>, Setup>();
                    services.ConfigureOptions<Setup>();
                    services.AddSingleton(setup);
                    services?.AddTransient<IConfigureOptions<RouteOptions>>(_ => setup);
                    services.Add(ServiceDescriptor.Scoped(_ => setup));
                    Container.RegisterInstance(setup);
                    Container.Decorate(setup);
                    (services!.ConfigureOptions<Setup>)();
                    services.AddSingleton<NotDeclared>();
                }
            }
            """);
        var tree = compilation.SyntaxTrees.Single(t => t.ToString().Contains("class Setup", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var typeArguments = new Dictionary<(SyntaxNode, string), bool>();

        var bound = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => RouteOptionsDetector.MayRegister(call, model, typeArguments))
            .Select(call => call.ToString());

        Assert.Equal(
            [
                "services.AddSingleton<IConfigureOptions<RouteOptions>, Setup>()",
                "services.ConfigureOptions<Setup>()",
                "services.AddSingleton(setup)",
                ".AddTransient<IConfigureOptions<RouteOptions>>(_ => setup)",
                "ServiceDescriptor.Scoped(_ => setup)",
                "Container.RegisterInstance(setup)",
                "Container.Decorate(setup)",
                "(services!.ConfigureOptions<Setup>)()",
                // A name that does not resolve is left to the call.
                "services.AddSingleton<NotDeclared>()",
            ],
            bound);
    }

    private static string Path(ExtractionResult result)
    {
        var resource = Assert.Single(result.Model.Rest);
        return $"{resource.RoutePrefix}|{Assert.Single(resource.Operations).Path}";
    }

    private const string AsWritten = "Api/Signals|{Id}/Beacons";
    private const string Lower = "api/signals|{Id}/beacons";

    [Fact]
    public void Without_RouteOptions_The_Paths_Are_As_Written()
    {
        var result = Extract();

        Assert.Equal(AsWritten, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Theory]
    [InlineData("services.Configure<RouteOptions>(o => o.LowercaseUrls = true);")]
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseUrls = true; o.AppendTrailingSlash = false; });")]
    [InlineData("services.AddRouting(o => o.LowercaseUrls = true);")]
    [InlineData("services.AddRouting(options => { options.LowercaseUrls = true; });")]
    [InlineData("services.PostConfigure<RouteOptions>(o => o.LowercaseUrls = true);")]
    [InlineData("services.ConfigureAll<RouteOptions>(o => o.LowercaseUrls = true);")]
    [InlineData("services.AddOptions<RouteOptions>().Configure(o => o.LowercaseUrls = true);")]
    [InlineData("services.AddOptions<RouteOptions>().Configure<IServiceProvider>((o, provider) => o.LowercaseUrls = true);")]
    // A method group and a helper of the source, followed as every options lambda is.
    [InlineData("services.Configure<RouteOptions>(Lower);")]
    [InlineData("services.AddRouting(Startup.Lower);")]
    [InlineData("services.Configure<RouteOptions>(o => Lower(o));")]
    // The framework's own methods on the options set nothing that is read here.
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseUrls = true; o.SetParameterPolicy<Microsoft.AspNetCore.Routing.Constraints.IntRouteConstraint>(\"number\"); });")]
    public void A_Constant_LowercaseUrls_Is_Read_Wherever_The_Options_Are_Configured(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(Lower, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Theory]
    [InlineData("public void Configure(RouteOptions options) => options.LowercaseUrls = true;", "IConfigureOptions<RouteOptions>", "services.AddSingleton<IConfigureOptions<RouteOptions>, RouteSetup>();")]
    [InlineData("void IConfigureOptions<RouteOptions>.Configure(RouteOptions options) { options.LowercaseUrls = true; }", "IConfigureOptions<RouteOptions>", "services.ConfigureOptions<RouteSetup>();")]
    [InlineData("public void PostConfigure(string? name, RouteOptions options) => options.LowercaseUrls = true;", "IPostConfigureOptions<RouteOptions>", "services.AddSingleton<IPostConfigureOptions<RouteOptions>>(new RouteSetup());")]
    public void A_Registered_Options_Class_Of_The_Backend_Is_Read(string member, string implements, string registration)
    {
        var result = Extract(registration, types: $$"""public sealed class RouteSetup : {{implements}} { {{member}} }""");

        Assert.Equal(Lower, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    /// <summary>A registration is found by what is written, before its call is bound (#431).</summary>
    [Theory]
    [InlineData("services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<RouteOptions>, global::Test.LowerSetup>();")]
    [InlineData("services.Add(ServiceDescriptor.Singleton<IConfigureOptions<RouteOptions>, LowerSetup>());")]
    [InlineData("ServiceCollectionServiceExtensions.AddSingleton<IConfigureOptions<RouteOptions>, LowerSetup>(services);")]
    [InlineData("services.AddModule();")]
    [InlineData("services.ConfigureOptions<LowerSetup?>();")]
    [InlineData("(services!.ConfigureOptions<LowerSetup>)();")]
    [InlineData("_ = new Holder(services);")]
    public void A_Registration_Is_Found_However_The_Class_Is_Named(string registration)
    {
        var result = Extract(registration, types: """
            public static class Module
            {
                public static IServiceCollection AddModule(this IServiceCollection services) => services.ConfigureOptions<Inner>();

                private sealed class Inner : IConfigureOptions<RouteOptions>
                {
                    public void Configure(RouteOptions options) => options.LowercaseUrls = true;
                }
            }

            public class Holds { public Holds(IServiceCollection services) { } }

            // Its nested class hides the one of the namespace, also in the arguments of the base class.
            public sealed class Nested { }
            public sealed class Holder(IServiceCollection services) : Holds(HOLDER)
            {
                public sealed class Nested : IConfigureOptions<RouteOptions>
                {
                    public void Configure(RouteOptions options) => options.LowercaseUrls = true;
                }
            }
            """.Replace("HOLDER", registration.Contains("Holder", StringComparison.Ordinal) ? "services.ConfigureOptions<Nested>()" : "services", StringComparison.Ordinal));

        Assert.Equal(Lower, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    /// <summary>The same in the top-level statements of a program, with an alias for the class (#431).</summary>
    [Fact]
    public void A_Registration_In_Top_Level_Statements_Is_Found()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Options;
            using Setup = Test.LowerSetup;

            var services = new ServiceCollection();
            services.AddSingleton<IConfigureOptions<RouteOptions>, Setup>();

            namespace Test
            {
                public sealed class LowerSetup : IConfigureOptions<RouteOptions>
                {
                    public void Configure(RouteOptions options) => options.LowercaseUrls = true;
                }

                [ApiController, Route("Api/[controller]")]
                public sealed class SignalsController : ControllerBase
                {
                    [HttpGet("{Id}/Beacons")] public int[] Beacons(int id) => [id];
                }
            }
            """);
        compilation = compilation.WithOptions(compilation.Options.WithOutputKind(Microsoft.CodeAnalysis.OutputKind.ConsoleApplication));
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(null),
        });

        Assert.Equal(Lower, Path(result));
    }

    [Theory]
    [InlineData("services.Configure<RouteOptions>(o => o.LowercaseUrls = false);")]
    // Other switches, and other options, are none of this.
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseQueryStrings = true; o.AppendTrailingSlash = true; });")]
    [InlineData("services.Configure<RouteOptions>(o => o.ConstraintMap.Add(\"slug\", typeof(Microsoft.AspNetCore.Routing.Constraints.AlphaRouteConstraint)));")]
    [InlineData("services.Configure<MvcOptions>(o => o.SuppressAsyncSuffixInActionNames = true);")]
    public void Without_A_Constant_True_The_Paths_Stay_As_Written(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(AsWritten, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Theory]
    [InlineData("services.Configure<RouteOptions>(o => o.LowercaseUrls = flag);", "no constant")]
    [InlineData("Action<RouteOptions> configure = Create(); services.Configure(configure);", "the argument of Configure")]
    [InlineData("services.AddRouting(Create());", "the argument of AddRouting")]
    [InlineData("services.Configure<RouteOptions>(configuration.GetSection(\"Routing\"));", "binds them from configuration")]
    [InlineData("services.AddOptions<RouteOptions>().BindConfiguration(\"Routing\");", "binds them from configuration")]
    [InlineData("services.Configure<RouteOptions>(o => configuration.GetSection(\"Routing\").Bind(o));", "ConfigurationBinder.Bind")]
    // A true that was read does not count where anything is doubtful (#361, review).
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseUrls = true; configuration.Bind(o); });", "ConfigurationBinder.Bind")]
    [InlineData("services.Configure<RouteOptions>(o => o.LowercaseUrls = true); services.Configure<RouteOptions>(o => o.LowercaseUrls = flag);", "no constant")]
    // Under a condition.
    [InlineData("services.Configure<RouteOptions>(o => { if (flag) o.LowercaseUrls = true; });", "under a condition")]
    [InlineData("services.Configure<RouteOptions>(o => { if (flag) Lower(o); });", "under a condition")]
    [InlineData("services.Configure<RouteOptions>(o => { try { o.LowercaseUrls = true; } catch (Exception) { } });", "under a condition")]
    [InlineData("services.Configure<RouteOptions>(o => { foreach (var _ in new[] { 1 }) o.LowercaseUrls = true; });", "under a condition")]
    [InlineData("services.Configure<RouteOptions>(o => _ = flag ? o.LowercaseUrls = true : false);", "under a condition")]
    [InlineData("if (flag) services.Configure<RouteOptions>(o => o.LowercaseUrls = true);", "under a condition")]
    [InlineData("#if !NEVER\nservices.Configure<RouteOptions>(o => o.LowercaseUrls = true);\n#endif", "#if")]
    // Constants that contradict each other, whatever their order and phase.
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseUrls = true; o.LowercaseUrls = false; });", "true in one place and to false in another")]
    [InlineData("services.PostConfigure<RouteOptions>(o => o.LowercaseUrls = true); services.Configure<RouteOptions>(o => o.LowercaseUrls = false);", "true in one place and to false in another")]
    [InlineData("services.AddSingleton<IConfigureOptions<RouteOptions>, LowerSetup>(); services.Configure<RouteOptions>(o => o.LowercaseUrls = false);", "true in one place and to false in another")]
    [InlineData("services.AddQuiet(); services.Configure<RouteOptions>(o => o.LowercaseUrls = true);", "true in one place and to false in another")]
    // Named options whose name is not read.
    [InlineData("services.Configure<RouteOptions>(configuration[\"Name\"], o => o.LowercaseUrls = true);", "name of the options")]
    // A registration whose implementation is not a class of the source.
    [InlineData("services.AddSingleton<IConfigureOptions<RouteOptions>>(new ConfigureNamedOptions<RouteOptions>(Options.DefaultName, o => o.LowercaseUrls = true));", "ConfigureNamedOptions, whose source is not read")]
    [InlineData("services.AddSingleton<IConfigureOptions<RouteOptions>>(_ => new LowerSetup());", "not a class of the source")]
    // The type argument is inferred, or the call is conditional (#431).
    [InlineData("IConfigureOptions<RouteOptions> setup = new LowerSetup(); services.AddSingleton(setup);", "not a class of the source")]
    [InlineData("services?.AddSingleton<IConfigureOptions<RouteOptions>, LowerSetup>();", "under a condition")]
    public void Options_Configured_By_Code_That_Cannot_Be_Read_Name_The_Key_And_Keep_The_Paths(string setup, string names)
    {
        var result = Extract(setup);

        Assert.Equal(AsWritten, Path(result));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2039");
        Assert.Equal("routeOptions.lowercaseUrls", warning.Subject);
        Assert.Contains(names, warning.Message);
        Assert.Contains("Set routeOptions.lowercaseUrls in signweave.yaml", warning.Message);
    }

    [Theory]
    [InlineData("false", "services.Configure<RouteOptions>(o => o.LowercaseUrls = true);", AsWritten)]
    [InlineData("true", "", Lower)]
    [InlineData("false", "services.Configure<RouteOptions>(o => o.LowercaseUrls = flag);", AsWritten)]
    [InlineData("true", "services.Configure<RouteOptions>(configuration.GetSection(\"Routing\"));", Lower)]
    public void The_Key_Wins_Over_The_Source_And_Ends_The_Warning(string value, string setup, string path)
    {
        var result = Extract(setup, yaml: $"routeOptions:\n  lowercaseUrls: {value}\n");

        Assert.Equal(path, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Theory]
    // A method nobody calls, and an options class nobody registers.
    [InlineData("static void Unused(IServiceCollection s) => s.Configure<RouteOptions>(o => o.LowercaseUrls = true);", "")]
    [InlineData("", "public static class Unused { public static void Run(IServiceCollection s) => s.AddRouting(o => o.LowercaseUrls = true); }")]
    [InlineData("", "public sealed class Idle : IConfigureOptions<RouteOptions> { public void Configure(RouteOptions o) => o.LowercaseUrls = true; }")]
    // Named options of another name: routing reads the default instance.
    [InlineData("services.Configure<RouteOptions>(\"other\", o => o.LowercaseUrls = true);", "")]
    [InlineData("services.AddOptions<RouteOptions>(\"other\").Configure(o => o.LowercaseUrls = true);", "")]
    // A call that is no registration, though its type argument is an options class (#431).
    [InlineData("_ = Options.Create(new LowerSetup());", "")]
    // LowercaseUrls of another type.
    [InlineData("services.Configure<RouteOptions>(o => { var d = new Dto { LowercaseUrls = true }; });", "public sealed class Dto { public bool LowercaseUrls { get; set; } }")]
    public void Code_That_Does_Not_Configure_The_Routing_Is_Not_Read(string setup, string types)
    {
        var result = Extract(setup, types: types);

        Assert.Equal(AsWritten, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Theory]
    [InlineData("services.Configure<RouteOptions>(Options.DefaultName, o => o.LowercaseUrls = true);")]
    [InlineData("services.Configure<RouteOptions>(\"\", o => o.LowercaseUrls = true);")]
    [InlineData("services.AddOptions<RouteOptions>(Options.DefaultName).Configure(o => o.LowercaseUrls = true);")]
    // Every name, the default one included.
    [InlineData("services.PostConfigureAll<RouteOptions>(o => o.LowercaseUrls = true);")]
    // A method of the source that is called, in another class.
    [InlineData("services.AddLower();")]
    // Agreeing constants, in two places.
    [InlineData("services.AddRouting(o => o.LowercaseUrls = true); services.Configure<RouteOptions>(o => o.LowercaseUrls = true);")]
    // The assignment to another type's LowercaseUrls is none of this (#361, review).
    [InlineData("services.Configure<RouteOptions>(o => { o.LowercaseUrls = true; var d = new Dto { LowercaseUrls = false }; });")]
    public void The_Default_Options_Are_Read_However_They_Are_Named(string setup)
    {
        var result = Extract(setup, types: "public sealed class Dto { public bool LowercaseUrls { get; set; } }");

        Assert.Equal(Lower, Path(result));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }

    [Fact]
    public void A_Block_Without_The_Key_Still_Reads_The_Source()
    {
        var result = Extract("services.AddRouting(o => o.LowercaseUrls = true);", yaml: "routeOptions:\n  suppressAsyncSuffixInActionNames: true\n");

        Assert.Equal(Lower, Path(result));
    }

    [Fact]
    public void Without_A_Controller_Nothing_Is_Read_Or_Reported()
    {
        var result = Extract("services.Configure<RouteOptions>(o => o.LowercaseUrls = flag);", controller: false);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2039");
    }
}
