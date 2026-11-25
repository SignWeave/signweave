using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #229: a parameter whose type the source registers in the container, and that names no
/// source, is a service under <c>[ApiController]</c> and no parameter of the operation. What the
/// framework injects is pinned by <c>RegisteredServiceBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RegisteredServiceTests
{
    // Entity Framework Core is no reference of the tests: its registration methods and its
    // context are stood in for by declarations of the same names.
    private const string Stubs = """
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext { }
            public class DbContextOptionsBuilder { }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public static class EntityFrameworkServiceCollectionExtensions
            {
                public static IServiceCollection AddDbContext<TContext>(this IServiceCollection services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder>? options = null)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
                public static IServiceCollection AddDbContext<TService, TImplementation>(this IServiceCollection services)
                    where TImplementation : Microsoft.EntityFrameworkCore.DbContext, TService => services;
                public static IServiceCollection AddDbContextPool<TContext>(this IServiceCollection services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> options)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
                public static IServiceCollection AddDbContextFactory<TContext>(this IServiceCollection services)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
                public static IServiceCollection AddPooledDbContextFactory<TContext>(this IServiceCollection services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> options)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
            }
        }
        """;

    private const string Library = """
        using Microsoft.Extensions.DependencyInjection;

        namespace Shared;

        public sealed class Mailer { public string Name => "mailer"; }

        public static class SharedRegistrations
        {
            public static IServiceCollection AddShared(this IServiceCollection services) => services.AddScoped<Mailer>();
        }
        """;

    private static ExtractionResult Extract(string registrations, string action, bool apiController = true, bool withLibrary = false)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection.Extensions;
            using Microsoft.Extensions.Hosting;
            namespace Test
            {
                public sealed class Clock { public string Now => "noon"; }
                public interface IStore { }
                public sealed class Store : IStore { public string Name { get; set; } = ""; }
                public sealed class Engine(IStore store) { public IStore Inner => store; }
                public class Repo<T> { }
                public sealed class ShopContext : DbContext { }
                public sealed class OtherContext : DbContext { }
                public interface IShop { }
                public sealed class ShopImpl : DbContext, IShop { }
                public sealed record Item(int Id);
                public sealed class Lookalike
                {
                    public void AddScoped<T>() { }
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, Type unknown, bool flag, Lookalike lookalike)
                    {
                        {{registrations}}
                    }
                }
                {{(apiController ? "[ApiController]" : "")}}
                [Route("t")] public sealed class TController : ControllerBase
                {
                    {{action}}
                }
            }
            {{Stubs}}
            """;
        var compilation = withLibrary ? CompilationFixture.BuildWithProjectReference(Library, source) : CompilationFixture.Build(source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    /// <summary>The operation's parameters by name, and <c>body</c> where it has one.</summary>
    private static string Parameters(ExtractionResult result)
    {
        var operation = result.Model.Rest.Single().Operations.Single();
        return string.Join(",", operation.Parameters.Select(p => p.Name).Concat(operation.Body is null ? [] : ["body"]));
    }

    /// <summary>What is reported about a parameter; the note about registrations that are not read has the subject <c>services</c>.</summary>
    private static IEnumerable<string> Doubts(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2052" && d.Subject != "services").Select(d => d.Message);

    [Theory]
    [InlineData("services.AddScoped<Clock>();")]
    [InlineData("services.AddTransient<Clock>();")]
    [InlineData("services.AddSingleton<Clock>();")]
    [InlineData("services.AddSingleton(new Clock());")]
    [InlineData("services.AddScoped<Clock>(_ => new Clock());")]
    [InlineData("services.AddScoped(_ => new Clock());")]
    [InlineData("services.AddScoped(typeof(Clock));")]
    [InlineData("services.AddScoped(typeof(Clock), typeof(Clock));")]
    [InlineData("services.AddScoped(typeof(Clock), _ => new Clock());")]
    [InlineData("services.TryAddScoped<Clock>();")]
    [InlineData("services.TryAddSingleton(typeof(Clock));")]
    [InlineData("services.Add(new ServiceDescriptor(typeof(Clock), typeof(Clock), ServiceLifetime.Scoped));")]
    [InlineData("services.TryAdd(ServiceDescriptor.Scoped<Clock, Clock>());")]
    [InlineData("services.Add(ServiceDescriptor.Describe(typeof(Clock), typeof(Clock), ServiceLifetime.Singleton));")]
    [InlineData("ServiceCollectionServiceExtensions.AddScoped<Clock>(services);")]
    // A condition around the registration is not evaluated.
    [InlineData("if (flag) services.AddScoped<Clock>();")]
    public void A_Type_That_Is_Registered_As_A_Service_Is_No_Parameter(string registration)
    {
        var result = Extract(registration, "[HttpGet] public int Get(Clock clock, int n) => 1;");

        Assert.Equal("n", Parameters(result));
        Assert.Empty(Doubts(result));
        // Nothing references the service's type any more.
        Assert.DoesNotContain(result.Model.Types, t => t.Name == "Clock");
    }

    [Theory]
    [InlineData("services.AddDbContext<ShopContext>();", "ShopContext db")]
    [InlineData("services.AddDbContext<ShopContext>(options => { });", "ShopContext db")]
    [InlineData("services.AddDbContextPool<ShopContext>(options => { });", "ShopContext db")]
    [InlineData("services.AddDbContextFactory<ShopContext>();", "ShopContext db")]
    [InlineData("services.AddDbContext<IShop, ShopImpl>();", "ShopImpl db")]
    [InlineData("services.AddHttpClient<Engine>();", "Engine engine")]
    [InlineData("services.AddHttpClient();", "System.Net.Http.HttpClient http")]
    [InlineData("services.AddHttpClient(\"named\");", "System.Net.Http.HttpClient http")]
    [InlineData("services.AddScoped(typeof(Repo<>));", "Repo<Item> repo")]
    public void The_Registration_Methods_Of_The_Framework_Are_Read(string registration, string parameter)
    {
        var result = Extract(registration, $"[HttpPost] public int Post({parameter}, Item item) => 1;");

        Assert.Equal("body", Parameters(result));
        Assert.Equal(new SignWeave.Core.IR.TypeId("Test.Item"), Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(result.Model.Rest.Single().Operations.Single().Body!.Type).Target);
        Assert.Empty(Doubts(result));
    }

    [Fact]
    public void A_Registration_In_An_Extension_Method_Of_A_Referenced_Project_Is_Read()
    {
        var result = Extract("Shared.SharedRegistrations.AddShared(services);", "[HttpGet] public int Get(Shared.Mailer mailer, int n) => 1;", withLibrary: true);

        Assert.Equal("n", Parameters(result));
    }

    [Theory]
    // Registered as the implementation of another type, as a hosted service, or under a key:
    // the container does not resolve the type itself, and the framework reads the body.
    [InlineData("services.AddScoped<IStore, Store>();", "Store store", "'store' (Store) is registered as IStore, not as a service of its own type")]
    [InlineData("services.AddScoped(typeof(IStore), typeof(Store));", "Store store", "'store' (Store) is registered as IStore, not as a service of its own type")]
    [InlineData("services.AddKeyedScoped<Store>(\"k\");", "Store store", "'store' (Store) is registered under a key")]
    // Nothing registers it, and it looks like a service.
    [InlineData("", "ShopContext db", "'db' (ShopContext) looks like a service: it derives from DbContext.")]
    [InlineData("services.AddDbContext<OtherContext>();", "ShopContext db", "'db' (ShopContext) looks like a service: it derives from DbContext.")]
    [InlineData("", "Engine engine", "'engine' (Engine) looks like a service: neither the serializer nor model binding can create it, since the constructor parameter 'store' is no property of it.")]
    // A registration that names its type in a variable is not read; a method of the same name on something else is none.
    [InlineData("services.AddScoped(unknown);", "Engine engine", "'engine' (Engine) looks like a service")]
    [InlineData("lookalike.AddScoped<Engine>();", "Engine engine", "'engine' (Engine) looks like a service")]
    // The backend turns the injection off.
    [InlineData("services.AddScoped<Store>(); services.Configure<ApiBehaviorOptions>(o => o.DisableImplicitFromServicesParameters = true);", "Store store",
        "'store' (Store) is registered as a service, but ApiBehaviorOptions.DisableImplicitFromServicesParameters is set, so the framework does not inject it without an attribute.")]
    [InlineData("services.AddScoped<Store>(); services.Configure<ApiBehaviorOptions>(o => o.DisableImplicitFromServicesParameters = flag);", "Store store",
        "'store' (Store) is registered as a service, but ApiBehaviorOptions.DisableImplicitFromServicesParameters is set to a value that is no constant")]
    public void What_Is_Not_Proven_To_Be_A_Service_Stays_The_Body_And_Is_Reported(string registration, string parameter, string doubt)
    {
        var result = Extract(registration, $"[HttpPost] public int Post({parameter}) => 1;");

        Assert.Equal("body", Parameters(result));
        Assert.StartsWith(doubt, Assert.Single(Doubts(result)));
    }

    [Theory]
    // Not registered, and nothing says it is a service: a body like any other.
    [InlineData("", "Store store")]
    [InlineData("", "Item item")]
    [InlineData("services.AddHostedService<Microsoft.Extensions.Hosting.BackgroundService>();", "Store store")]
    public void A_Type_That_Is_Not_Registered_Is_The_Body_Without_A_Warning(string registration, string parameter)
    {
        var result = Extract(registration, $"[HttpPost] public int Post({parameter}) => 1;");

        Assert.Equal("body", Parameters(result));
        Assert.Empty(Doubts(result));
    }

    [Theory]
    // An attribute that names a source decides, whatever the container has.
    [InlineData("[HttpPost] public int Post([FromBody] Store store) => 1;", "body")]
    [InlineData("[HttpGet] public int Get([FromQuery] Store store) => 1;", "store")]
    [InlineData("[HttpGet] public int Get([FromServices] Store store, int n) => 1;", "n")]
    public void An_Attribute_That_Names_A_Source_Wins_Over_The_Registration(string action, string parameters)
    {
        var result = Extract("services.AddScoped<Store>();", action);

        Assert.Equal(parameters, Parameters(result));
        Assert.Empty(Doubts(result));
    }

    [Fact]
    public void Without_ApiController_A_Registered_Type_Stays_A_Parameter_And_Is_Reported()
    {
        // The framework injects nothing there without an attribute: it binds a new object from the request.
        var result = Extract("services.AddScoped<Store>();", "[HttpGet] public int Get(Store store, int n) => 1;", apiController: false);

        Assert.Equal("store,n", Parameters(result));
        Assert.StartsWith("'store' (Store) is registered as a service, but its controller has no [ApiController]", Assert.Single(Doubts(result)));
    }

    [Fact]
    public void Without_ApiController_A_Type_That_Only_Looks_Like_A_Service_Is_Not_Reported()
        => Assert.Empty(Doubts(Extract("", "[HttpGet] public int Get([FromQuery] int n, Store store) => 1;", apiController: false)));

    // ── Only a registration that runs counts ──

    private const string Helpers = """
        public static class Registrations
        {
            public static IServiceCollection AddUsed(this IServiceCollection services) => services.AddInner();
            private static IServiceCollection AddInner(this IServiceCollection services) => services.AddScoped<Store>();
            public static IServiceCollection AddUnused(this IServiceCollection services) => services.AddScoped<Store>();
            public static void Apply(IServiceCollection services) => services.AddScoped<Store>();
            public static void Each(IServiceCollection services, Action<IServiceCollection> configure) => configure(services);
        }
        """;

    private static ExtractionResult ExtractProgram(string program, string action, string helpers = Helpers, string library = "", string libraryUsing = "")
    {
        var source = $$"""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            using Test;
            {{libraryUsing}}

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            {{program}}
            builder.Build().Run();

            namespace Test
            {
                public sealed class Store { public string Name { get; set; } = ""; }
                {{helpers}}
                [ApiController, Route("t")] public sealed class TController : ControllerBase
                {
                    {{action}}
                }
            }
            """;
        var compilation = library.Length > 0
            ? CompilationFixture.BuildWithProjectReference(library, source)
            : CompilationFixture.Build(source);
        compilation = compilation.WithOptions(compilation.Options.WithOutputKind(Microsoft.CodeAnalysis.OutputKind.ConsoleApplication));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    [Theory]
    [InlineData("builder.Services.AddScoped<Store>();")]
    // Through the methods the program calls, also a method it only names.
    [InlineData("builder.Services.AddUsed();")]
    [InlineData("Registrations.Apply(builder.Services);")]
    [InlineData("Registrations.Each(builder.Services, Registrations.Apply);")]
    [InlineData("Registrations.Each(builder.Services, services => services.AddScoped<Store>());")]
    [InlineData("void Local(IServiceCollection services) => services.AddScoped<Store>(); Local(builder.Services);")]
    // A condition around it is not evaluated.
    [InlineData("if (args.Length > 0) builder.Services.AddUsed();")]
    public void A_Registration_The_Program_Reaches_Counts(string program)
        => Assert.Equal("n", Parameters(ExtractProgram(program, "[HttpPost] public int Post(Store store, int n) => 1;")));

    [Theory]
    // An extension method nobody calls registers nothing: the type is the body it was.
    [InlineData("")]
    [InlineData("builder.Services.AddSingleton<object>();")]
    public void A_Registration_Nobody_Calls_Does_Not_Count(string program)
    {
        var result = ExtractProgram(program, "[HttpPost] public int Post(Store store) => 1;");

        Assert.Equal("body", Parameters(result));
        Assert.Empty(Doubts(result));
    }

    private const string SharedLibrary = """
        using Microsoft.Extensions.DependencyInjection;

        namespace Shared;

        public sealed class Mailer { public string Name { get; set; } = "mailer"; }
        public sealed class Ledger { public string Name { get; set; } = "ledger"; }

        public static class SharedRegistrations
        {
            public static IServiceCollection AddShared(this IServiceCollection services) => services.AddMail();
            public static IServiceCollection AddMail(this IServiceCollection services) => services.AddScoped<Mailer>();
            public static IServiceCollection AddLedger(this IServiceCollection services) => services.AddScoped<Ledger>();
        }
        """;

    [Fact]
    public void The_Walk_Goes_Into_A_Referenced_Project_And_Reads_Only_What_Is_Called_There()
    {
        const string Action = "[HttpPost(\"m\")] public int Mail(Shared.Mailer mailer) => 1; [HttpPost(\"l\")] public int Ledger(Shared.Ledger ledger) => 1;";
        var result = ExtractProgram("builder.Services.AddShared();", Action, library: SharedLibrary, libraryUsing: "using Shared;");
        var operations = result.Model.Rest.Single().Operations.ToDictionary(o => o.Name);

        // AddShared calls AddMail; nobody calls AddLedger.
        Assert.Null(operations["Mail"].Body);
        Assert.NotNull(operations["Ledger"].Body);
    }

    [Fact]
    public void A_Library_Without_A_Program_Has_No_Caller_To_Ask_And_Every_Registration_Counts()
    {
        // The controllers of a class library are hosted by another project, which is where its
        // registration methods are called.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            namespace Test;
            public sealed class Store { public string Name { get; set; } = ""; }
            public static class Registrations
            {
                public static IServiceCollection AddLibrary(this IServiceCollection services) => services.AddScoped<Store>();
            }
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpPost] public int Post(Store store, int n) => 1;
            }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        Assert.Equal("n", Parameters(result));
    }

    // ── What is injected is visible where it could have been the body ──

    [Fact]
    public void A_Registered_Type_That_Could_Be_A_Body_Is_Named_Where_The_Operation_Has_None()
    {
        // Store has a constructor without parameters and a settable member: a request could fill it.
        var result = Extract("services.AddScoped<Store>();", "[HttpPost] public int Post(Store store, int n) => 1;");

        Assert.Equal("n", Parameters(result));
        Assert.Equal(
            "'store' (Store) is registered as a service, so the framework injects it and the operation has no request body. "
            + "The type could be read from a body as well (it has a constructor without parameters and members a request can set); "
            + "if a request supplies it, put [FromBody] on the parameter. With [FromServices] the injection is said in the source, and this warning goes.",
            Assert.Single(Doubts(result)));
    }

    [Theory]
    // Next to a real body the service is no candidate: the framework would not start with two.
    [InlineData("[HttpPost] public int Post(Store store, Item item) => 1;")]
    // A typical backend: a context, a repository and a service, with and without a body.
    [InlineData("[HttpGet(\"{id}\")] public int Get(int id, ShopContext db) => 1;")]
    [InlineData("[HttpPost(\"{id}/cancel\")] public int Cancel(int id, Engine engine, ShopContext db) => 1;")]
    [InlineData("[HttpDelete(\"{id}\")] public int Delete(int id, Repo<Item> repo, Clock clock) => 1;")]
    [InlineData("[HttpPut(\"{id}\")] public int Put(int id, Item item, Engine engine, ShopContext db, Repo<Item> repo) => 1;")]
    public void A_Service_Of_A_Typical_Backend_Is_Left_Out_Without_A_Word(string action)
    {
        var result = Extract(
            "services.AddScoped<Store>(); services.AddDbContext<ShopContext>(); services.AddScoped<Engine>(); services.AddScoped(typeof(Repo<>)); services.AddSingleton<Clock>();",
            action);

        Assert.DoesNotContain(result.Model.Rest.Single().Operations.Single().Parameters, p => p.Name is "db" or "engine" or "repo" or "clock" or "store");
        Assert.Empty(Doubts(result));
    }

    [Fact]
    public void An_Operation_Whose_Only_Body_Was_A_Service_Has_No_Body_And_No_Validation_Arm()
    {
        const string Action = "[HttpPost] public Item Post(Engine engine) => new(1);";

        // Not registered: the body, and with it the 400 of [ApiController]'s model validation.
        Assert.Equal([200, 400], Extract("", Action).Model.Rest.Single().Operations.Single().Responses.Select(r => r.StatusCode));

        var registered = Extract("services.AddScoped<Engine>();", Action).Model;
        Assert.Null(registered.Rest.Single().Operations.Single().Body);
        Assert.Equal([200], registered.Rest.Single().Operations.Single().Responses.Select(r => r.StatusCode));
        Assert.DoesNotContain(registered.Types, t => t.Name is "Engine" or "IStore");
    }

    // ── What is seen and cannot be read ──

    [Theory]
    [InlineData("services.AddScoped(unknown);", "AddScoped")]
    [InlineData("services.AddSingleton(unknown, unknown);", "AddSingleton")]
    [InlineData("services.Add(new ServiceDescriptor(unknown, unknown, ServiceLifetime.Scoped));", "ServiceDescriptor")]
    public void A_Registration_Whose_Type_Is_Not_Written_Is_Reported_Once_Per_Run(string registration, string named)
    {
        var result = Extract(registration + " " + registration, "[HttpPost] public int Post(Item item) => 1;");

        var reported = Assert.Single(result.Diagnostics, d => d.Code == "SW2052");
        Assert.Equal("services", reported.Subject);
        Assert.StartsWith("The backend registers services in a way that is not read", reported.Message);
        Assert.Contains(named, reported.Message);
        Assert.Contains("[FromServices]", reported.Message);
    }

    [Fact]
    public void Registrations_That_Are_Read_Give_No_Such_Warning()
        => Assert.DoesNotContain(
            Extract("services.AddScoped<Store>(); services.AddControllers(); services.AddHttpClient();", "[HttpPost] public int Post(Item item) => 1;").Diagnostics,
            d => d.Code == "SW2052");

    [Fact]
    public void AddPooledDbContextFactory_Registers_The_Context_Too()
    {
        var result = Extract("services.AddPooledDbContextFactory<ShopContext>(options => { });", "[HttpPost] public int Post(ShopContext db, Item item) => 1;");

        Assert.Equal("body", Parameters(result));
        Assert.Empty(Doubts(result));
    }
}
