using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Analysis;

/// <summary>
/// #368, #382, #383: the order of <c>AddProblemDetails()</c> and the registration of MVC. From the
/// one builder the source creates, the first call of either on its <c>Services</c> decides where
/// everything before it is the shared framework's and registers no problem writer, read one level
/// deep into an extension method of the source; otherwise "MVC first" is read where all calls are
/// literal calls on one service collection in one method body, and "service first" only where, in
/// addition, that body creates the builder. A source that registers or implements a writer or the
/// service is not read. Everything else is not read, with the reason (<c>ProblemDetailsOrderTests</c>
/// of the .NET adapter measures what each order writes).
/// </summary>
public sealed class ProblemWriterOrderTests
{
    private const string Usings = """
        using System;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.DependencyInjection.Extensions;
        using Microsoft.Extensions.Hosting;
        """;

    private const string Own = """
        public interface IFoo { }

        public sealed class Foo : IFoo { }

        public sealed class KioskOptions { public string Name { get; set; } = ""; }

        public static class KioskSetup
        {
            public static IServiceCollection AddKiosk(this IServiceCollection services) => services;

            public static string Name => "kiosk";
        }
        """;

    /// <summary>
    /// A library of a package (read from a file that is not the shared framework's): a problem
    /// writer and a descriptor of it, a stand-in for an assembly scan (Scrutor's <c>Scan</c>), and
    /// a method that registers MVC.
    /// </summary>
    private static readonly Lazy<MetadataReference> Library = new(() =>
    {
        var library = CompilationFixture.Build("""
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.Extensions.DependencyInjection;

            namespace KioskShared;

            public sealed class KioskProblemWriter : IProblemDetailsWriter
            {
                public bool CanWrite(ProblemDetailsContext context) => true;
                public ValueTask WriteAsync(ProblemDetailsContext context) => default;
            }

            public abstract class KioskWriterBase : IProblemDetailsWriter
            {
                public bool CanWrite(ProblemDetailsContext context) => true;
                public ValueTask WriteAsync(ProblemDetailsContext context) => default;
            }

            public static class KioskProblems
            {
                public static ServiceDescriptor Writer => ServiceDescriptor.Singleton<IProblemDetailsWriter, KioskProblemWriter>();
            }

            public sealed class TypeSelector
            {
                public TypeSelector FromAssemblyOf<T>() => this;
            }

            public static class KioskScanning
            {
                public static IServiceCollection Scan(this IServiceCollection services, Action<TypeSelector> select) => services;

                public static IServiceCollection AddKioskDefaults(this IServiceCollection services) => services.AddControllers().Services;

                public static IServiceCollection AddKioskStore(this IServiceCollection services, string connection) => services;

                public static IServiceCollection Decorate<TService>(this IServiceCollection services) => services;
            }
            """, "KioskShared");
        using var image = new MemoryStream();
        var emitted = library.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    });

    /// <summary>The order in a backend whose <c>Startup.Configure</c> gets the collection as a parameter.</summary>
    private static ProblemWriterReading Read(string configure, string more = "")
        => ReadCompilation(CompilationFixture.Build($$"""
            {{Usings}}

            namespace Kiosk;

            public static class Startup
            {
                public static void Configure(IServiceCollection services, IServiceCollection other, Action<IServiceCollection> configure, bool flag)
                {
                    {{configure}}
                }
            }

            {{Own}}

            {{more}}
            """));

    /// <summary>The order in top-level statements after <c>var builder = WebApplication.CreateBuilder(args);</c>.</summary>
    private static ProblemWriterReading ReadProgram(string registrations, string more = "", string birth = "var builder = WebApplication.CreateBuilder(args);", string header = "")
    {
        var program = $"{Usings}\nusing KioskShared;\n{header}\n{birth}\n{registrations}\nvar app = builder.Build();\napp.MapControllers();\napp.Run();\n";
        var compilation = CSharpCompilation.Create(
            "Program",
            [CSharpSyntaxTree.ParseText(program, new CSharpParseOptions(LanguageVersion.CSharp12)), CSharpSyntaxTree.ParseText($"{Usings}\nusing KioskShared;\n{Own}\n{more}", new CSharpParseOptions(LanguageVersion.CSharp12))],
            CompilationFixture.Build("").References.Append(Library.Value),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        return ReadCompilation(compilation);
    }

    /// <summary>The order of a whole Program.cs, as <paramref name="program"/> has it.</summary>
    private static ProblemWriterReading ReadWhole(string program, string more = "")
    {
        var compilation = CSharpCompilation.Create(
            "Program",
            [CSharpSyntaxTree.ParseText($"{Usings}\nusing KioskShared;\n{program}\n", new CSharpParseOptions(LanguageVersion.CSharp12)), CSharpSyntaxTree.ParseText($"{Usings}\nusing KioskShared;\n{Own}\n{more}", new CSharpParseOptions(LanguageVersion.CSharp12))],
            CompilationFixture.Build("").References.Append(Library.Value),
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        return ReadCompilation(compilation);
    }

    private static ProblemWriterReading ReadCompilation(Compilation compilation)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return ProblemWriterOrderDetector.Read(compilation, StatusCodePagesDetector.AddsProblemDetails(compilation));
    }

    /// <summary>A Program.cs as a backend has it, before <c>AddProblemDetails()</c>.</summary>
    public const string TypicalProgram = """
        builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("https://kiosk.example").AllowAnyHeader()));
        builder.Services.AddAuthentication().AddCookie(o => o.LoginPath = "/login");
        builder.Services.AddAuthorization(o => o.AddPolicy("staff", p => p.RequireRole("staff")));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSignalR();
        builder.Services.Configure<KioskOptions>(builder.Configuration.GetSection("Kiosk"));
        builder.Services.AddScoped<IFoo, Foo>();
        builder.Services.AddSingleton<IFoo>(_ => new Foo());
        builder.Services.AddHostedService<Worker>();
        var origin = builder.Configuration["Kiosk:Origin"] ?? "none";
        if (builder.Environment.IsDevelopment())
            builder.Services.AddDistributedMemoryCache();
        """;

    private const string Worker = "public sealed class Worker : Microsoft.Extensions.Hosting.BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken stoppingToken) => System.Threading.Tasks.Task.CompletedTask; }";

    public static TheoryData<string> ServiceFirst => new()
    {
        "builder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();",
        "builder.Services.AddProblemDetails().AddControllers();",
        "builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions[\"kioskId\"] = KioskSetup.Name);\nbuilder.Services.AddControllers();",
        "builder.Services.AddProblemDetails().AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.WriteIndented = true);",
        "builder.Services.AddProblemDetails(); var mvc = builder.Services.AddControllers();",
        // Twice: the first registers the writer.
        "builder.Services.AddProblemDetails(); builder.Services.AddControllers(); builder.Services.AddProblemDetails();",
        // Each call that registers MVC.
        "builder.Services.AddProblemDetails(); builder.Services.AddControllersWithViews();",
        "builder.Services.AddProblemDetails(); builder.Services.AddMvc();",
        "builder.Services.AddProblemDetails(); builder.Services.AddMvcCore();",
        "builder.Services.AddProblemDetails(); builder.Services.AddRazorPages(); builder.Services.AddControllers();",
        // A Program.cs as a backend has it.
        TypicalProgram + "\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();",
        // Between and after the calls, anything.
        "builder.Services.AddProblemDetails(); builder.Services.AddKiosk(); builder.Services.Add(KioskShared.KioskProblems.Writer); builder.Services.AddControllers();",
        // In a chain before it.
        "builder.Services.AddCors().AddProblemDetails().AddControllers();",
        // The generic forms of TryAdd and RemoveAll, with the service type seen.
        "builder.Services.TryAddSingleton<IFoo, Foo>(); builder.Services.TryAddSingleton<KioskOptions>(); builder.Services.TryAddScoped<Foo>(); builder.Services.RemoveAll<IFoo>();\n" + ServiceFirstCalls,
        // A guard that throws registers nothing.
        "var origin = builder.Configuration[\"Kiosk:Origin\"] ?? throw new InvalidOperationException(\"no origin\");\nif (string.IsNullOrEmpty(origin)) throw new InvalidOperationException(\"no origin\");\n" + ServiceFirstCalls,
        "if (builder.Environment.IsProduction()) { throw new InvalidOperationException(\"not here\"); }\n" + ServiceFirstCalls,
        // typeof(Program).Assembly handed to a method of the shared framework.
        "builder.Configuration.AddUserSecrets(typeof(Program).Assembly);\n" + ServiceFirstCalls,
    };

    [Theory]
    [MemberData(nameof(ServiceFirst))]
    public void Literal_Calls_On_The_Services_Of_A_Builder_Created_There_With_The_Shared_Framework_Before_Are_Read_As_Service_First(string registrations)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(registrations, Worker));
    }

    [Theory]
    [InlineData("var builder = WebApplication.CreateSlimBuilder(args);")]
    [InlineData("var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = args });")]
    [InlineData("WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = \"Kiosk\" });")]
    public void Each_Builder_That_Registers_No_Writer_Is_A_Birth(string birth)
    {
        Assert.Equal(ProblemWriterOrder.ServiceFirst, ReadProgram("builder.Services.AddProblemDetails(); builder.Services.AddControllers();", birth: birth).Order);
    }

    [Fact]
    public void A_Method_That_Creates_The_Builder_Is_A_Body()
    {
        var reading = Read("", """
            public static class KioskHost
            {
                public static WebApplicationBuilder Create(string[] args)
                {
                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddProblemDetails();
                    builder.Services.AddControllers();
                    return builder;
                }
            }
            """);

        Assert.Equal(ProblemWriterOrder.ServiceFirst, reading.Order);
    }

    public static TheoryData<string, string, string> NotServiceFirst => new()
    {
        // (a) a descriptor of a package, added to the collection.
        { "builder.Services.Add(KioskShared.KioskProblems.Writer);", "", "builder.Services.Add(KioskShared.KioskProblems.Writer) before AddProblemDetails() can register any service" },
        // The primitives of dependency injection, which can register any service.
        { "builder.Services.Add(ServiceDescriptor.Singleton(typeof(IFoo), typeof(Foo)));", "", "can register any service" },
        { "builder.Services.Insert(0, ServiceDescriptor.Singleton<IFoo, Foo>());", "", "can register any service" },
        { "builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IFoo, Foo>());", "", "can register any service" },
        { "builder.Services.Replace(ServiceDescriptor.Singleton<IFoo, Foo>());", "", "can register any service" },
        { "builder.Services.TryAdd(ServiceDescriptor.Singleton<IFoo, Foo>());", "", "can register any service" },
        { "builder.Services.RemoveAll(typeof(IFoo));", "", "can register any service" },
        { "builder.Services.AddSingleton(typeof(IFoo), typeof(Foo));", "", "can register any service" },
        { "builder.Services.AddScoped(typeof(IFoo), _ => new Foo());", "", "can register any service" },
        { "builder.Host.ConfigureServices(s => s.Add(ServiceDescriptor.Singleton<IFoo, Foo>()));", "", "can register any service" },
        // (b) an assembly scan of a package.
        { "builder.Services.Scan(s => s.FromAssemblyOf<KioskShared.KioskProblemWriter>());", "", "is code of the backend's own or of a package" },
        // A method of the backend's own, of a package (a database context of a package), a delegate.
        { "Setup.Prepare(builder.Services);", "public static class Setup { public static void Prepare(IServiceCollection services) { } }", "Setup.Prepare(builder.Services) before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework" },
        { "builder.Services.AddKioskStore(builder.Configuration.GetConnectionString(\"kiosk\")!);", "", "is code of the backend's own or of a package" },
        { "Action<IServiceCollection> add = s => { }; add(builder.Services);", "", "calls a delegate or a local function" },
        { "void Add() { } Add();", "", "calls a delegate or a local function" },
        { "var name = KioskSetup.Name;", "", "KioskSetup.Name before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework" },
        { "var foo = new Foo();", "", "is code of the backend's own or of a package" },
        // In a lambda, a call of the backend's own.
        { "builder.Services.Configure<KioskOptions>(o => o.Name = KioskSetup.Name.ToUpperInvariant());", "", "" },
        { "builder.Services.AddCors(o => Policies.Add(o));", "public static class Policies { public static void Add(Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions options) { } }", "is code of the backend's own or of a package" },
    };

    [Theory]
    [MemberData(nameof(NotServiceFirst))]
    public void Anything_But_The_Shared_Framework_Before_AddProblemDetails_Is_Not_Understood(string before, string more, string why)
    {
        var reading = ReadProgram(before + "\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", more);

        if (why.Length == 0)
        {
            // A lambda may read members of any assembly.
            Assert.Equal(ProblemWriterOrder.ServiceFirst, reading.Order);
            return;
        }
        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.Contains(why, reading.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Typical_Program_With_A_Database_Context_Of_A_Package_Is_Not_Read()
    {
        var reading = ReadProgram(TypicalProgram + "\nbuilder.Services.AddKioskStore(\"Data Source=kiosk.db\");\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", Worker);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.StartsWith("builder.Services.AddKioskStore(\"Data Source=kiosk.db\") before AddProblemDetails() is code of the backend's own or of a package", reading.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Collection_That_Comes_From_Outside_Is_Not_Read_As_Service_First()
    {
        // (c) a package registers MVC before the method, which the method cannot see.
        var reading = ReadProgram(
            "builder.Services.AddKioskDefaults();\nSetup.Configure(builder.Services);",
            "public static class Setup { public static void Configure(IServiceCollection services) { services.AddProblemDetails(); services.AddControllers(); } }");

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.Unread, "builder.Services.AddKioskDefaults() before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework" + Movable), reading);
        Assert.Equal(ProblemWriterOrder.Unread, Read("services.AddProblemDetails(); services.AddControllers();").Order);
        // A static method that is no extension method is not followed (#383).
        Assert.Equal(
            new ProblemWriterReading(ProblemWriterOrder.Unread, "Setup.Configure(builder.Services) before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework" + Movable),
            ReadProgram("Setup.Configure(builder.Services);", "public static class Setup { public static void Configure(IServiceCollection services) { services.AddProblemDetails(); services.AddControllers(); } }"));
    }

    [Fact]
    public void A_Preprocessor_Directive_Among_The_Calls_Is_Not_Read()
    {
        // (d) DEBUG is not defined here: the #else branch is read.
        var reading = ReadProgram("#if DEBUG\nbuilder.Services.AddControllers();\nbuilder.Services.AddProblemDetails();\n#else\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();\n#endif");

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.Unread, "a preprocessor directive (#if, #elif, #else, #endif) is among the statements before AddProblemDetails()" + Movable), reading);
    }

    [Theory]
    // (e) a local that holds one collection, then another.
    [InlineData("IServiceCollection s = new ServiceCollection();\ns.AddProblemDetails();\ns = builder.Services;\ns.AddControllers();\ns.AddProblemDetails();")]
    // The builder assigned again.
    [InlineData("builder.Services.AddProblemDetails();\nbuilder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddControllers();")]
    // Services of the builder and a local that holds it are two collections to the reading.
    [InlineData("var services = builder.Services;\nservices.AddProblemDetails();\nbuilder.Services.AddControllers();")]
    [InlineData("var services = builder.Services;\nservices.AddProblemDetails();\nservices.AddControllers();")]
    public void A_Collection_That_Is_Not_Services_Of_The_Builder_Created_There_Is_Not_Read_As_Service_First(string registrations)
    {
        Assert.Equal(ProblemWriterOrder.Unread, ReadProgram(registrations).Order);
    }

    public static TheoryData<string> MvcFirst => new()
    {
        "services.AddControllers(); services.AddProblemDetails();",
        "services.AddControllers().Services.AddProblemDetails();",
        "services.AddRazorPages(); services.AddProblemDetails();",
        "services.AddMvcCore(); services.AddProblemDetails(); services.AddControllers();",
        "services.AddControllers(); services.AddProblemDetails(); services.AddProblemDetails();",
        // What comes before does not matter: MVC's writer is registered first.
        "configure(services); services.AddControllers(); services.AddProblemDetails();",
    };

    [Theory]
    [MemberData(nameof(MvcFirst))]
    public void Literal_Calls_In_One_Method_With_MVC_First_Are_Read_As_MVC_First(string configure)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.MvcFirst), Read(configure));
    }

    [Fact]
    public void In_Top_Level_Statements_MVC_First_Is_Read_As_Well()
    {
        Assert.Equal(ProblemWriterOrder.MvcFirst, ReadProgram("builder.Services.AddKiosk();\nbuilder.Services.AddControllers();\nbuilder.Services.AddProblemDetails();").Order);
    }

    public static TheoryData<string, string, string> Unread => new()
    {
        // In a helper of the backend's own, or in two methods.
        { "services.AddKioskProblems(); services.AddControllers();", "public static class Problems { public static IServiceCollection AddKioskProblems(this IServiceCollection services) => services.AddProblemDetails(); }", "AddProblemDetails() and AddControllers() are not all called in one method" },
        { "services.AddProblemDetails();", "public static class Mvc { public static void Add(IServiceCollection services) => services.AddControllers(); }", "AddProblemDetails() and AddControllers() are not all called in one method" },
        // No registration of MVC in the source.
        { "services.AddProblemDetails();", "", "the source calls none of AddControllers(), AddControllersWithViews(), AddMvc(), AddMvcCore() and AddRazorPages()" },
        // Conditional, in a lambda, in a local function, in a try.
        { "if (flag) services.AddProblemDetails(); services.AddControllers();", "", "services.AddProblemDetails() is not a statement of a method body" },
        { "services.AddProblemDetails(); if (flag) { services.AddControllers(); }", "", "services.AddControllers() is not a statement of a method body" },
        { "Action add = () => services.AddProblemDetails(); add(); services.AddControllers();", "", "is not a statement of a method body" },
        { "void Add() => services.AddProblemDetails(); Add(); services.AddControllers();", "", "is not a statement of a method body" },
        { "try { services.AddProblemDetails(); } finally { } services.AddControllers();", "", "AddProblemDetails() and AddControllers() are not all called in one method" },
        // On two collections.
        { "other.AddProblemDetails(); services.AddControllers();", "", "the calls are made on more than one service collection" },
        // A writer or a problem details service of the backend's own (#382).
        { "services.AddProblemDetails(); services.AddControllers();", "public sealed class KioskWriter : IProblemDetailsWriter { public bool CanWrite(ProblemDetailsContext context) => true; public System.Threading.Tasks.ValueTask WriteAsync(ProblemDetailsContext context) => default; }", "the source declares KioskWriter, which implements IProblemDetailsWriter" },
        { "services.AddProblemDetails(); services.AddControllers(); services.AddSingleton<IProblemDetailsService>(_ => null!);", "", "services.AddSingleton<IProblemDetailsService>(_ => null!) names IProblemDetailsService where it can register a service" },
    };

    [Theory]
    [MemberData(nameof(Unread))]
    public void Anything_Else_Is_Not_Read_And_Says_Why(string configure, string more, string why)
    {
        var reading = Read(configure, more);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.Contains(why, reading.Why, StringComparison.Ordinal);
    }

    private const string Movable = "; AddProblemDetails() called directly after the builder is created, before that, is read";

    private const string ServiceFirstCalls = "builder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();";

    private const string Writer = "IProblemDetailsWriter where it can register a service";

    private const string Service = "IProblemDetailsService where it can register a service";

    public static TheoryData<string, string, string> ChangesTheWriter => new()
    {
        // A registration of a writer of a package, after the calls or elsewhere, in any form.
        { "builder.Services.AddSingleton<IProblemDetailsWriter, KioskShared.KioskProblemWriter>();", "", Writer },
        { "builder.Services.AddScoped<IProblemDetailsWriter>(_ => new KioskShared.KioskProblemWriter());", "", Writer },
        { "builder.Services.AddTransient(typeof(IProblemDetailsWriter), typeof(KioskShared.KioskProblemWriter));", "", Writer },
        { "builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IProblemDetailsWriter, KioskShared.KioskProblemWriter>());", "", Writer },
        { "builder.Services.TryAddSingleton<IProblemDetailsService>(_ => null!);", "", Service },
        { "builder.Services.Replace(ServiceDescriptor.Singleton<IProblemDetailsService>(_ => null!));", "", Service },
        { "builder.Services.Add(new ServiceDescriptor(typeof(IProblemDetailsWriter), typeof(KioskShared.KioskProblemWriter), ServiceLifetime.Singleton));", "", "new ServiceDescriptor(typeof(IProblemDetailsWriter), typeof(KioskShared.Kiosk... names " + Writer },
        { "builder.Services.Add(ServiceDescriptor.Describe(typeof(IProblemDetailsWriter), typeof(KioskShared.KioskProblemWriter), ServiceLifetime.Singleton));", "", Writer },
        { "builder.Services.RemoveAll(typeof(IProblemDetailsWriter));", "", Writer },
        // The type argument inferred from a factory.
        { "builder.Services.AddSingleton(_ => (IProblemDetailsWriter)new KioskShared.KioskProblemWriter());", "", Writer },
        // A method of a package that takes the type (Scrutor's Decorate).
        { "builder.Services.Decorate<IProblemDetailsService>();", "", Service },
        // In a helper of the backend's own, wherever it is called.
        { "", "public static class Writers { public static void Add(IServiceCollection services) => services.AddSingleton<IProblemDetailsWriter, KioskShared.KioskProblemWriter>(); }", Writer },
        { "", "public static class Writers { public static void Add<T>(IServiceCollection services) where T : class { } public static void Use(IServiceCollection services) => Add<IProblemDetailsWriter>(services); }", "Add<IProblemDetailsWriter>(services) names " + Writer },
        // A type of the source that implements one, directly, through an interface of its own or a base of a package.
        { "", "public sealed class LoudWriter : KioskShared.KioskWriterBase { }", "the source declares LoudWriter, which implements IProblemDetailsWriter" },
        { "", "public interface ILoudWriter : IProblemDetailsWriter { }", "the source declares ILoudWriter, which implements IProblemDetailsWriter" },
        { "", "public sealed class Problems : IProblemDetailsService { public System.Threading.Tasks.ValueTask WriteAsync(ProblemDetailsContext context) => default; }", "the source declares Problems, which implements IProblemDetailsService" },
        // A descriptor whose type the source does not show, put before the framework's writers or in their place, or one taken away.
        { "builder.Services.Insert(0, KioskShared.KioskProblems.Writer);", "", "builder.Services.Insert(0, KioskShared.KioskProblems.Writer) " + Reorders },
        { "builder.Services[0] = KioskShared.KioskProblems.Writer;", "", "builder.Services[0] = KioskShared.KioskProblems.Writer " + Reorders },
        { "builder.Services.Replace(KioskShared.KioskProblems.Writer);", "", Reorders },
        { "builder.Services.Remove(KioskShared.KioskProblems.Writer);", "", Reorders },
        { "builder.Services.RemoveAt(0);", "", Reorders },
        { "builder.Services.Clear();", "", Reorders },
        { "builder.Services.RemoveAll(Type.GetType(\"Kiosk.Writer\")!);", "", Reorders },
        { "", "public static class Writers { public static void Put(IServiceCollection services, ServiceDescriptor descriptor) => services.Insert(0, descriptor); }", "services.Insert(0, descriptor) " + Reorders },
        // A generic method of the source that is no registration primitive: said as what it is.
        {
            "",
            "public static class Lookup { public static T Get<T>(IServiceProvider services) where T : notnull => services.GetRequiredService<T>(); public static object Problems(IServiceProvider services) => Get<IProblemDetailsService>(services); }",
            "Get<IProblemDetailsService>(services) has IProblemDetailsService as a type argument of Get(), which SignWeave cannot tell from a registration"
        },
    };

    private const string Reorders = "changes the service collection with a descriptor whose service type the source does not show, which can put a problem writer before the framework's or take one away";

    [Theory]
    [MemberData(nameof(ChangesTheWriter))]
    public void A_Registration_Or_An_Implementation_Of_A_Writer_Or_The_Service_Leaves_The_Order_Unread(string registrations, string more, string why)
    {
        var reading = ReadProgram(ServiceFirstCalls + "\n" + registrations, more);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
    }

    [Fact]
    public void A_Registration_Under_An_Alias_Leaves_The_Order_Unread()
    {
        var reading = ReadProgram(ServiceFirstCalls + "\nbuilder.Services.AddSingleton<Writer, KioskShared.KioskProblemWriter>();", header: "using Writer = Microsoft.AspNetCore.Http.IProblemDetailsWriter;");

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.Unread, "builder.Services.AddSingleton<Writer, KioskShared.KioskProblemWriter>() names Writer where it can register a service"), reading);
    }

    public static TheoryData<string, string> UsesTheService => new()
    {
        // A middleware that writes its refusals through the service.
        {
            "",
            """
            public sealed class RefusalMiddleware(RequestDelegate next)
            {
                public async System.Threading.Tasks.Task InvokeAsync(HttpContext context, IProblemDetailsService problems)
                {
                    if (context.Request.Headers.ContainsKey("X-Refuse"))
                    {
                        context.Response.StatusCode = 400;
                        await problems.WriteAsync(new ProblemDetailsContext { HttpContext = context });
                        return;
                    }
                    await next(context);
                }
            }
            """
        },
        // A constructor dependency, a field, a property, a list of the writers, a resolution.
        {
            "",
            """
            public sealed class Refusals(IProblemDetailsService problems, System.Collections.Generic.IEnumerable<IProblemDetailsWriter> writers)
            {
                private readonly IProblemDetailsService _problems = problems;
                public IProblemDetailsService Problems => _problems;
                public int Count => System.Linq.Enumerable.Count(System.Linq.Enumerable.OfType<IProblemDetailsWriter>(writers));
                public IProblemDetailsWriter? First => System.Linq.Enumerable.FirstOrDefault(writers);
                public static object Resolve(IServiceProvider services)
                    => new object[]
                    {
                        services.GetRequiredService<IProblemDetailsService>(),
                        services.GetService(typeof(IProblemDetailsWriter))!,
                        services.GetServices<IProblemDetailsWriter>(),
                        ActivatorUtilities.GetServiceOrCreateInstance<IProblemDetailsService>(services),
                        new System.Collections.Generic.List<IProblemDetailsWriter>(),
                        nameof(IProblemDetailsWriter),
                    };
                public static bool Is(object value) => value is IProblemDetailsService || (IProblemDetailsWriter?)value is not null;
            }
            """
        },
        // A minimal endpoint that takes the service.
        { "builder.Services.AddSingleton<IFoo, Foo>();", "public static class Endpoints { public static IResult Refuse(IProblemDetailsService problems) => Results.Problem(); }" },
        // A descriptor of another service put first, replaced or taken away; one of a package appended.
        { "builder.Services.Insert(0, ServiceDescriptor.Singleton<IFoo, Foo>());", "" },
        { "builder.Services.Insert(0, new ServiceDescriptor(typeof(IFoo), typeof(Foo), ServiceLifetime.Singleton));", "" },
        { "builder.Services.Replace(ServiceDescriptor.Singleton(typeof(IFoo), typeof(Foo)));", "" },
        { "builder.Services.RemoveAll(typeof(IFoo));", "" },
        { "builder.Services[0] = ServiceDescriptor.Scoped<IFoo, Foo>();", "" },
        { "builder.Services.Add(KioskShared.KioskProblems.Writer);", "" },
    };

    [Theory]
    [MemberData(nameof(UsesTheService))]
    public void Using_The_Service_Or_The_Writers_Does_Not_Keep_The_Order_From_Being_Read(string registrations, string more)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(ServiceFirstCalls + "\n" + registrations, more));
    }

    /// <summary>An extension method of the source, <c>AddApi</c>, with the body given.</summary>
    private static string Api(string body, string parameters = "", string returns = "void")
        => $"public static class ApiSetup {{ public static {returns} AddApi(this IServiceCollection services{parameters}) {body} }}";

    public static TheoryData<string, string> FollowedServiceFirst => new()
    {
        // Both calls in an extension method of the source (#383).
        { "builder.Services.AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); }") },
        { "builder.Services.AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); return services; }", returns: "IServiceCollection") },
        { "builder.Services.AddApi();", Api("=> services.AddProblemDetails().AddControllers();", returns: "IMvcBuilder") },
        { "var mvc = builder.Services.AddApi();", Api("{ services.AddCors(); return services.AddProblemDetails().AddControllers(); }", returns: "IMvcBuilder") },
        // As a static call, at the end of a chain, with an argument, after the shared framework.
        { "ApiSetup.AddApi(builder.Services);", Api("{ services.AddProblemDetails(); services.AddControllers(); }") },
        { "builder.Services.AddCors().AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); }") },
        { "builder.Services.AddApi(builder.Configuration);", Api("{ services.Configure<KioskOptions>(configuration.GetSection(\"Kiosk\")); services.AddProblemDetails(); services.AddControllers(); }", ", IConfiguration configuration") },
        { TypicalProgram + "\nbuilder.Services.AddApi();", Api("{ services.AddHttpContextAccessor(); services.AddProblemDetails(); services.AddControllers(); }") + Worker },
        // AddProblemDetails() in it, MVC after it in Program.cs.
        { "builder.Services.AddApi();\nbuilder.Services.AddControllers();", Api("=> services.AddProblemDetails();", returns: "IServiceCollection") },
        // In a chain, the helper runs first (and decides) before the call after it.
        { "builder.Services.AddApi().AddControllers();", Api("=> services.AddProblemDetails();", returns: "IServiceCollection") },
        // A helper that registers nothing, then the calls.
        { "builder.Services.AddKiosk();\nbuilder.Services.AddKiosk();\nbuilder.Services.AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); }") },
        // What comes after AddProblemDetails() in it does not matter: a branch, a second level, a package.
        { "builder.Services.AddApi();", Api("{ services.AddProblemDetails(); if (views) services.AddControllersWithViews(); else services.AddControllers(); services.AddKiosk(); services.AddKioskDefaults(); }", ", bool views = false") },
    };

    [Theory]
    [MemberData(nameof(FollowedServiceFirst))]
    public void An_Extension_Method_Of_The_Source_Is_Read_One_Level_Deep(string registrations, string more)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(registrations, more));
    }

    public static TheoryData<string, string> FirstDecides => new()
    {
        // AddProblemDetails() first, MVC in an extension method of the source called after it (#383).
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); }") },
        // Or anywhere after it: in a branch, in a method of the backend's own, by a package, in Startup.
        { "builder.Services.AddProblemDetails();\nif (builder.Environment.IsDevelopment()) builder.Services.AddControllersWithViews(); else builder.Services.AddControllers();", "" },
        { "builder.Services.AddProblemDetails();\nSetup.Configure(builder.Services);", "public static class Setup { public static void Configure(IServiceCollection services) { services.AddKioskStore(\"kiosk\"); services.AddControllers(); } }" },
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddKioskDefaults();", "" },
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddKioskStore(\"kiosk\");\nbuilder.Services.AddControllers();", "" },
        // A second AddProblemDetails() elsewhere, after it.
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); services.AddProblemDetails(); }") },
        { TypicalProgram + "\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); }") + Worker },
    };

    [Theory]
    [MemberData(nameof(FirstDecides))]
    public void AddProblemDetails_First_On_The_Builder_Decides_Wherever_MVC_Comes_After(string registrations, string more)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(registrations, more));
    }

    public static TheoryData<string, string> FollowedMvcFirst => new()
    {
        // In a chain, the helper runs first.
        { "builder.Services.AddApi().AddProblemDetails();", Api("=> services.AddControllers().Services;", returns: "IServiceCollection") },
        { "builder.Services.AddControllers();\nbuilder.Services.AddApi();", Api("{ services.AddProblemDetails(); }") },
        { "builder.Services.AddApi();", Api("{ services.AddControllers(); services.AddProblemDetails(); }") },
        { "builder.Services.AddApi();\nbuilder.Services.AddProblemDetails();", Api("=> services.AddControllers();", returns: "IMvcBuilder") },
    };

    [Theory]
    [MemberData(nameof(FollowedMvcFirst))]
    public void MVC_First_Is_Read_Through_The_Extension_Method_As_Well(string registrations, string more)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.MvcFirst), ReadProgram(registrations, more));
    }

    public static TheoryData<string, string, string> NotFollowed => new()
    {
        // A registration of MVC of a package before AddProblemDetails() in the helper.
        { "builder.Services.AddApi();", Api("{ services.AddKioskDefaults(); services.AddProblemDetails(); services.AddControllers(); }"), "services.AddKioskDefaults() before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework (in AddApi())" },
        // The helper after a call that is not understood.
        { "builder.Services.AddKioskStore(\"kiosk\");\nbuilder.Services.AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); }"), "builder.Services.AddKioskStore(\"kiosk\") before AddProblemDetails() is code of the backend's own or of a package" },
        // A branch, a lambda, a return, a directive before the calls in it.
        { "builder.Services.AddApi();", Api("{ if (views) services.AddControllersWithViews(); services.AddProblemDetails(); services.AddControllers(); }", ", bool views = false"), "services.AddControllersWithViews() before AddProblemDetails() can register any service (in AddApi())" },
        { "builder.Services.AddApi();", Api("{ Action add = () => services.AddProblemDetails(); add(); services.AddControllers(); }"), "can register any service (in AddApi())" },
        { "builder.Services.AddApi();", Api("{ if (views) return; services.AddProblemDetails(); services.AddControllers(); }", ", bool views = false"), "if (views) return; can leave out the statements after it before AddProblemDetails() (in AddApi())" },
        { "builder.Services.AddApi();", Api("{\n#if DEBUG\nservices.AddControllers();\n#endif\nservices.AddProblemDetails(); services.AddControllers(); }"), "a preprocessor directive (#if, #elif, #else, #endif) is among the statements before AddProblemDetails() (in AddApi())" },
        // A second level.
        { "builder.Services.AddApi();", Api("{ services.AddInner(); services.AddControllers(); }") + " public static class Inner { public static IServiceCollection AddInner(this IServiceCollection services) => services.AddProblemDetails(); }", "services.AddInner() before AddProblemDetails() (in AddApi()) is a method of the backend's own; a helper is followed one level deep only" },
        // The parameter assigned again.
        { "builder.Services.AddApi();", Api("{ services = services.AddCors(); services.AddProblemDetails(); services.AddControllers(); }"), "AddApi() assigns its parameter services again" },
        // On a local that holds the collection, which is another collection to the reading.
        { "var services = builder.Services;\nservices.AddApi();", Api("{ services.AddProblemDetails(); services.AddControllers(); }"), "" },
        // Handed a delegate, which it can run before AddProblemDetails(), through the framework as well.
        {
            "builder.Services.AddApi(s => s.AddControllers());",
            Api("{ new System.Collections.Generic.List<IServiceCollection> { services }.ForEach(parts); services.AddProblemDetails(); }", ", Action<IServiceCollection> parts"),
            "builder.Services.AddApi(s => s.AddControllers()) hands AddApi() a delegate (parts), which it can run before AddProblemDetails(); a helper called with a delegate is not followed"
        },
        { "builder.Services.AddApi(Parts.Add);", Api("{ parts(services); services.AddProblemDetails(); }", ", Action<IServiceCollection> parts") + " public static class Parts { public static void Add(IServiceCollection services) => services.AddControllers(); }", "hands AddApi() a delegate (parts)" },
        // The collection handed on in it.
        { "builder.Services.AddApi();", Api("{ new System.Collections.Generic.List<IServiceCollection> { services }.ForEach(_ => { }); services.AddProblemDetails(); services.AddControllers(); }"), "is handed on, where code can register anything on it (in AddApi())" },
    };

    [Theory]
    [MemberData(nameof(NotFollowed))]
    public void What_Is_Not_Understood_In_Or_Before_The_Extension_Method_Leaves_The_Order_Unread(string registrations, string more, string why)
    {
        var reading = ReadProgram(registrations, more);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
    }

    public static TheoryData<string, string> AnotherHost => new()
    {
        // A second builder with MVC first: which one serves the controllers is not known.
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); }") + " public static class Other { public static void Make() { var other = WebApplication.CreateBuilder(); other.Services.AddControllers(); other.Services.AddProblemDetails(); } }" },
        // MVC registered on a collection in a static initializer.
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); }") + " public static class Early { public static readonly IServiceCollection Services = new ServiceCollection().AddControllers().Services; }" },
        { "builder.Services.AddProblemDetails();\nbuilder.Services.AddApi();", Api("{ services.AddControllers(); }") + " public static class Generic { public static object Make() => Host.CreateApplicationBuilder(); }" },
    };

    [Theory]
    [MemberData(nameof(AnotherHost))]
    public void Another_Host_Or_Collection_In_The_Source_Keeps_The_Reading_To_One_Method(string registrations, string more)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.Unread, "AddProblemDetails() and AddControllers() are not all called in one method"), ReadProgram(registrations, more));
    }

    [Fact]
    public void A_Hosting_Startup_Of_The_Application_Leaves_The_Order_Unread()
    {
        // It runs inside CreateBuilder(), and can register MVC first (measured).
        var reading = ReadProgram(
            ServiceFirstCalls,
            "public sealed class KioskStartup : Microsoft.AspNetCore.Hosting.IHostingStartup { public void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) { } }",
            header: "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(KioskStartup))]");

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.StartsWith("the source declares a hosting startup ([assembly: HostingStartup(KioskStartup)])", reading.Why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var builder = WebApplication.CreateSlimBuilder(args);")]
    [InlineData("var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = args });")]
    public void A_Hosting_Startup_Is_No_Obstacle_Where_Only_A_Builder_Is_Created_That_Does_Not_Run_It(string birth)
    {
        // Measured: CreateSlimBuilder() and CreateEmptyBuilder() do not run it.
        var reading = ReadProgram(
            ServiceFirstCalls,
            "public sealed class KioskStartup : Microsoft.AspNetCore.Hosting.IHostingStartup { public void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) { } }",
            birth: birth,
            header: "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(KioskStartup))]");

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), reading);
    }

    private const string ArbitraryCode = "can run code the source does not show (reflection, Activator, System.Type, expression trees)";

    public static TheoryData<string, string, string> NotOfTheReadShapes => new()
    {
        // Reflection, and its relatives, run code of any assembly: MVC registered through it.
        {
            "foreach (var installer in typeof(Program).Assembly.GetTypes())\n    installer.GetMethod(\"Install\")?.Invoke(null, [builder.Services]);",
            "public static class MvcInstaller { public static void Install(IServiceCollection services) => services.AddControllers(); }",
            ArbitraryCode
        },
        { "Activator.CreateInstance(typeof(Modules), builder.Services);", "public sealed class Modules { public Modules(IServiceCollection services) => services.AddControllers(); }", "Activator.CreateInstance(typeof(Modules), builder.Services) before AddProblemDetails() " + ArbitraryCode },
        { "Type.GetType(\"Kiosk.Installer\")!.GetMethod(\"Install\")!.Invoke(null, [builder.Services]);", "", ArbitraryCode },
        { "typeof(Foo).TypeInitializer?.Invoke(null, null);", "", ArbitraryCode },
        { "builder.Services.AddCors(o => Activator.CreateInstance(typeof(Foo)));", "", ArbitraryCode },
        { "System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Foo).TypeHandle);", "", ArbitraryCode },
        // The builder or its services handed on.
        { "new System.Collections.Generic.List<IServiceCollection> { builder.Services }.ForEach(_ => { });", "", "builder.Services before AddProblemDetails() is handed on, where code can register anything on it" },
        { "var services = builder.Services;", "", "is handed on" },
        // A statement of another kind, a call on something else, a declaration of something else.
        { "foreach (var name in new[] { \"kiosk\" }) { }", "", "is a statement of a kind that is not read there" },
        { "Console.WriteLine(\"kiosk\");", "", "Console.WriteLine(\"kiosk\") before AddProblemDetails() is no call on the builder or its services" },
        { "var configuration = builder.Configuration;", "", "declares configuration, which is no simple value" },
    };

    [Theory]
    [MemberData(nameof(NotOfTheReadShapes))]
    public void Before_AddProblemDetails_Only_The_Read_Shapes_Are_Understood(string before, string more, string why)
    {
        var reading = ReadProgram(before + "\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", more);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
    }

    [Theory]
    [InlineData("var port = builder.Configuration.GetValue<int>(\"Kiosk:Port\");\nconst string Name = \"kiosk\";\nAction<string> log = _ => { };")]
    [InlineData("if (builder.Environment.IsProduction()) { builder.WebHost.UseSetting(\"urls\", \"http://*:80\"); } else builder.Services.AddCors();")]
    [InlineData("builder.Configuration[\"Kiosk:Name\"] = \"kiosk\";\nbuilder.Environment.ApplicationName = \"kiosk\";")]
    [InlineData("builder.Host.ConfigureHostOptions(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));")]
    public void The_Read_Shapes_Before_AddProblemDetails_Are_Understood(string before)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(before + "\n" + ServiceFirstCalls));
    }

    public static TheoryData<string, string, string> MoreThanOneVariable => new()
    {
        { "object a = MvcRegistrar.Register(builder), b = builder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", "public static class MvcRegistrar { public static object Register(WebApplicationBuilder builder) => builder.Services.AddControllers(); }", "declares more than one variable, which SignWeave does not read around AddProblemDetails(); AddProblemDetails() called directly after the builder is created, before that, is read" },
        { "IServiceCollection a = builder.Services.AddKiosk(), b = builder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", "", "declares more than one variable" },
        { "IServiceCollection a = builder.Services, b = builder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();", "", "declares more than one variable" },
    };

    [Theory]
    [MemberData(nameof(MoreThanOneVariable))]
    public void A_Declaration_Of_More_Than_One_Variable_With_The_Deciding_Call_Leaves_The_Order_Unread(string registrations, string more, string why)
    {
        var reading = ReadProgram(registrations, more);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
    }

    public static TheoryData<string, string> BeforeTheBuilder => new()
    {
        // It can set what CreateBuilder() reads: a hosting startup of a referenced assembly.
        { "Environment.SetEnvironmentVariable(\"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES\", \"Kiosk\");", " before the builder is created is not read there, where only declarations of simple values are: it can set what WebApplication.CreateBuilder() reads, such as a hosting startup" },
        { "Startup.Prepare();", "Startup.Prepare(); before the builder is created is not read there" },
        { "var options = new WebApplicationOptions { Args = args };", "var options = new WebApplicationOptions { Args = args }; before the builder is created declares options, which is no simple value" },
        { "var name = KioskSetup.Name;", "KioskSetup.Name before the builder is created is code of the backend's own or of a package" },
    };

    [Theory]
    [MemberData(nameof(BeforeTheBuilder))]
    public void Before_The_Builder_Only_Declarations_Of_Simple_Values_Are_Read(string before, string why)
    {
        var reading = ReadProgram(ServiceFirstCalls, "public static class Startup { public static void Prepare() { } }", birth: before + "\nvar builder = WebApplication.CreateBuilder(args);");

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
        Assert.DoesNotContain("called directly after the builder is created", reading.Why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("const string Name = \"kiosk\";\nvar port = 5000;\nvar verbose = args.Length > 1;\nAction<string> log = _ => { };")]
    public void Declarations_Of_Simple_Values_Before_The_Builder_Are_Read(string before)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadProgram(ServiceFirstCalls, birth: before + "\nvar builder = WebApplication.CreateBuilder(args);"));
    }

    [Fact]
    public void The_Builder_In_Main_Is_Read()
    {
        var reading = Read("", """
            public static class KioskProgram
            {
                public static void Main(string[] args)
                {
                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddProblemDetails();
                    builder.Services.AddControllers();
                    builder.Build().Run();
                }
            }
            """);

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), reading);
    }

    public static TheoryData<string, string> InATry => new()
    {
        { "try\n{\n", "\n}\nfinally { Console.WriteLine(\"done\"); }" },
        { "try\n{\n", "\n}\ncatch (Exception e) { Console.WriteLine(e); }\nfinally { Console.WriteLine(\"done\"); }" },
        { "const string Name = \"kiosk\";\ntry\n{\n", "\n}\ncatch (InvalidOperationException) { }" },
    };

    [Theory]
    [MemberData(nameof(InATry))]
    public void A_Program_In_A_Try_Is_Read_As_A_Body(string open, string close)
    {
        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.ServiceFirst), ReadWhole(open + "var builder = WebApplication.CreateBuilder(args);\n" + ServiceFirstCalls + "\nvar app = builder.Build();\napp.Run();" + close));
    }

    [Theory]
    // A logger of a package set up before it: as before AddProblemDetails().
    [InlineData("Startup.Prepare();\ntry\n{\n", "\n}\nfinally { }", "Startup.Prepare(); before the builder is created is not read there")]
    // A filter on a catch runs code while the exception is thrown.
    [InlineData("try\n{\n", "\n}\ncatch (Exception e) when (KioskSetup.Name.Length > 0) { }", "")]
    public void What_Runs_Before_A_Program_In_A_Try_Is_Read_As_Before_The_Builder(string open, string close, string why)
    {
        var reading = ReadWhole(open + "var builder = WebApplication.CreateBuilder(args);\n" + ServiceFirstCalls + "\nvar app = builder.Build();\napp.Run();" + close, "public static class Startup { public static void Prepare() { } }");

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.True(reading.Why!.Contains(why, StringComparison.Ordinal), reading.Why);
    }

    [Fact]
    public void A_Return_In_A_Helper_Ends_It()
    {
        // What follows the return does not run: MVC is registered first.
        var reading = ReadProgram("builder.Services.AddApi();\nbuilder.Services.AddControllers();", Api("{ return services; services.AddProblemDetails(); }", returns: "IServiceCollection"));

        Assert.Equal(new ProblemWriterReading(ProblemWriterOrder.MvcFirst), reading);
    }

    [Fact]
    public void A_Return_Before_AddProblemDetails_Where_The_Builder_Is_Created_Leaves_The_Order_Unread()
    {
        var reading = Read("", """
            public static class KioskHost
            {
                public static WebApplicationBuilder Create(string[] args)
                {
                    var builder = WebApplication.CreateBuilder(args);
                    return builder;
                    builder.Services.AddProblemDetails();
                    builder.Services.AddControllers();
                }
            }
            """);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
    }

    [Fact]
    public void A_Return_In_A_Helper_Before_The_Deciding_Call_After_It_Is_Read()
    {
        Assert.Equal(
            new ProblemWriterReading(ProblemWriterOrder.ServiceFirst),
            ReadProgram("builder.Services.AddApi();\n" + ServiceFirstCalls, Api("{ services.AddCors(); return services; }", returns: "IServiceCollection")));
    }

    [Fact]
    public void An_Optional_Delegate_That_Is_Not_Passed_Is_No_Obstacle()
    {
        Assert.Equal(
            new ProblemWriterReading(ProblemWriterOrder.ServiceFirst),
            ReadProgram("builder.Services.AddApi();\nbuilder.Services.AddControllers();", Api("{ services.AddProblemDetails(); extra?.Invoke(services); }", ", Action<IServiceCollection>? extra = null")));
    }

    [Fact]
    public void A_Package_Call_With_The_Assembly_Of_The_Program_Is_Unread_Because_Of_The_Package()
    {
        var reading = ReadProgram("builder.Services.AddKioskStore(typeof(Program).Assembly.GetName().Name!);\n" + ServiceFirstCalls);

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
        Assert.StartsWith("builder.Services.AddKioskStore(typeof(Program).Assembly.GetName().Name!) before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework; AddProblemDetails() called directly after the builder is created, before that, is read", reading.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Goto_Before_AddProblemDetails_Leaves_The_Order_Unread()
    {
        var reading = ReadProgram("goto add;\nadd:\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddControllers();");

        Assert.Equal(ProblemWriterOrder.Unread, reading.Order);
    }

    [Fact]
    public void Without_AddProblemDetails_There_Is_No_Order()
    {
        Assert.Equal(ProblemWriterReading.None, Read("services.AddControllers();"));
    }
}
