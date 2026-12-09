using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #368, the premise: what the problem writer of a controller action writes, by the order in
/// which the backend itself registers <c>AddProblemDetails()</c> and MVC, in a hosted backend
/// whose <c>Startup.Configure</c> makes the calls (the host adds none before them). Asked without
/// an <c>Accept</c> header (HttpClient) and with <c>Accept: */*</c> (fetch); a line has both
/// answers where they differ.
/// </summary>
public sealed class ProblemDetailsOrderTests
{
    private const string Source = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Kiosk;

        public sealed record Lantern(int Id, string Name);

        public interface IFoo { }

        public sealed class Foo : IFoo { }

        public sealed class KioskOptions { public string Name { get; set; } = ""; }

        public sealed class FlavorProblem : ProblemDetails
        {
            public required string Flavor { get; init; }
        }

        [JsonPolymorphic, JsonDerivedType(typeof(PolyProblem), "base"), JsonDerivedType(typeof(HotProblem), "hot")]
        public class PolyProblem : ProblemDetails
        {
            public required string Taste { get; init; }
        }

        public sealed class HotProblem : PolyProblem
        {
            public int Glow { get; init; }
        }

        // A writer of the backend's own: it writes every problem with a member of its own.
        public sealed class KioskWriter : IProblemDetailsWriter
        {
            public bool CanWrite(ProblemDetailsContext context) => true;

            public ValueTask WriteAsync(ProblemDetailsContext context)
                => new(context.HttpContext.Response.WriteAsJsonAsync(new { writer = "kiosk", status = context.ProblemDetails.Status }));
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                /*CONFIGURE*/
            }
        }

        [ApiController, Route("kiosk")]
        public sealed class KioskController : ControllerBase
        {
            [HttpGet("flavor")]
            public Results<Ok<Lantern>, ProblemHttpResult> Flavor() => TypedResults.Problem(new FlavorProblem { Flavor = "sour", Status = 409 });

            [HttpGet("validation")]
            public ProblemHttpResult Validation() => TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["shade"] = ["too dim"] }) { Status = 422 });

            // The status of model validation (#367).
            [HttpGet("validation-400")]
            public ProblemHttpResult Validation400() => TypedResults.Problem(new HttpValidationProblemDetails(new Dictionary<string, string[]> { ["shade"] = ["too dim"] }) { Status = 400 });

            // The typed validation problem (#343).
            [HttpGet("typed-validation")]
            public Results<Ok<Lantern>, ValidationProblem> TypedValidation() => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["shade"] = ["too dim"] });

            [HttpGet("poly")]
            public ProblemHttpResult Poly() => TypedResults.Problem(new HotProblem { Taste = "smoky", Glow = 2, Status = 409 });

            // Model validation's own 400.
            [HttpPost("add")]
            public Ok<Lantern> Add(Lantern lantern) => TypedResults.Ok(lantern);
        }

        // Without [ApiController].
        [Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpGet("flavor")]
            public Results<Ok<Lantern>, ProblemHttpResult> Flavor() => TypedResults.Problem(new FlavorProblem { Flavor = "sour", Status = 409 });
        }
        """;

    private static readonly string[] Paths = ["kiosk/flavor", "kiosk/validation", "kiosk/validation-400", "kiosk/typed-validation", "kiosk/poly", "kiosk/add", "plain/flavor"];

    private static async Task<string[]> Table(string configure)
    {
        await using var backend = await InlineBackend.HostAsync(Source.Replace("/*CONFIGURE*/", configure, StringComparison.Ordinal), ownRegistration: true);
        var lines = new List<string>();
        foreach (var path in Paths)
        {
            var answers = new List<string>();
            foreach (var header in new[] { null, "*/*" })
            {
                using var request = path == "kiosk/add"
                    ? new HttpRequestMessage(HttpMethod.Post, "/" + path) { Content = new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json") }
                    : new HttpRequestMessage(HttpMethod.Get, "/" + path);
                if (header is not null)
                    request.Headers.Add("Accept", header);
                using var response = await backend.Http.SendAsync(request);
                answers.Add($"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType ?? "-"} {Members(await response.Content.ReadAsStringAsync())}");
            }
            lines.Add($"{path}: {string.Join(" | ", answers.Distinct())}");
        }
        return [.. lines];
    }

    /// <summary>The body's member names, sorted, with the values of the members that may be lost.</summary>
    private static string Members(string body)
    {
        if (body.Length == 0 || JsonNode.Parse(body) is not JsonObject json)
            return "(no object)";
        return string.Join(",", json.Select(p => p.Key).Order(StringComparer.Ordinal).Select(name => name switch
        {
            "flavor" or "errors" or "$type" or "taste" or "glow" or "writer" => $"{name}={json[name]!.ToJsonString()}",
            _ => name,
        }));
    }

    private const string ModelValidation = "kiosk/add: 400 application/problem+json errors={\"Name\":[\"The Name field is required.\"]},status,title,traceId,type";

    /// <summary>MVC's writer first: the members of the subclass, the variant and errors are gone; no body without [ApiController].</summary>
    private static readonly string[] MvcFirst =
    [
        "kiosk/flavor: 409 application/problem+json status,title,traceId,type",
        "kiosk/validation: 422 application/problem+json status,title,traceId,type",
        "kiosk/validation-400: 400 application/problem+json status,title,traceId,type",
        "kiosk/typed-validation: 400 application/problem+json status,title,traceId,type",
        "kiosk/poly: 409 application/problem+json status,title,traceId,type",
        // Model validation's own 400 has its errors in every order.
        ModelValidation,
        "plain/flavor: 409 - (no object)",
    ];

    /// <summary>The service's own writer first: the members and errors arrive, a discriminator does not.</summary>
    private static readonly string[] ServiceFirst =
    [
        "kiosk/flavor: 409 application/problem+json flavor=\"sour\",status,title,traceId,type",
        "kiosk/validation: 422 application/problem+json errors={\"shade\":[\"too dim\"]},status,title,traceId,type",
        "kiosk/validation-400: 400 application/problem+json errors={\"shade\":[\"too dim\"]},status,title,traceId,type",
        "kiosk/typed-validation: 400 application/problem+json errors={\"shade\":[\"too dim\"]},status,title,traceId,type",
        "kiosk/poly: 409 application/problem+json glow=2,status,taste=\"smoky\",title,traceId,type",
        ModelValidation,
        "plain/flavor: 409 application/problem+json flavor=\"sour\",status,title,traceId,type",
    ];

    public static TheoryData<string> MvcFirstSetUps => new()
    {
        "services.AddControllers(); services.AddProblemDetails();",
        "services.AddControllers().Services.AddProblemDetails();",
        "services.AddControllers(); services.AddProblemDetails(); services.AddProblemDetails();",
        // Each call that registers MVC registers its writer.
        "services.AddControllersWithViews(); services.AddProblemDetails();",
        "services.AddMvc(); services.AddProblemDetails();",
        "services.AddMvcCore().AddDataAnnotations(); services.AddProblemDetails();",
        "services.AddRazorPages(); services.AddProblemDetails();",
        // A writer of the backend's own registered after both is never asked.
        "services.AddControllers(); services.AddProblemDetails(); services.AddSingleton<IProblemDetailsWriter, KioskWriter>();",
    };

    [Theory]
    [MemberData(nameof(MvcFirstSetUps))]
    public async Task With_MVC_Registered_First_Its_Writer_Drops_The_Members(string configure)
    {
        Assert.Equal(MvcFirst, await Table(configure));
    }

    public static TheoryData<string> ServiceFirstSetUps => new()
    {
        "services.AddProblemDetails(); services.AddControllers();",
        "services.AddProblemDetails().AddControllers();",
        // The first call registers the writer; a second one adds nothing.
        "services.AddProblemDetails(); services.AddControllers(); services.AddProblemDetails();",
        "services.AddProblemDetails(); services.AddControllersWithViews();",
        "services.AddProblemDetails(); services.AddMvc();",
        "services.AddProblemDetails(); services.AddMvcCore().AddDataAnnotations();",
        "services.AddProblemDetails(); services.AddRazorPages(); services.AddControllers();",
        // A writer of the backend's own after the service's own is never asked.
        "services.AddProblemDetails(); services.AddControllers(); services.AddSingleton<IProblemDetailsWriter, KioskWriter>();",
        "services.AddProblemDetails(); services.AddSingleton<IProblemDetailsWriter, KioskWriter>(); services.AddControllers();",
        // What a Program.cs typically registers before (#368, ProblemWriterOrderTests).
        "services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin())); services.AddAuthentication().AddCookie(); services.AddAuthorization(); services.AddHttpContextAccessor(); "
            + "services.AddSignalR(); services.Configure<KioskOptions>(o => o.Name = \"k\"); services.AddScoped<IFoo, Foo>(); services.AddProblemDetails(); services.AddControllers();",
    };

    [Theory]
    [MemberData(nameof(ServiceFirstSetUps))]
    public async Task With_AddProblemDetails_Registered_First_The_Members_Arrive(string configure)
    {
        Assert.Equal(ServiceFirst, await Table(configure));
    }

    [Fact]
    public async Task CustomizeProblemDetails_Adds_To_Either_Writer()
    {
        var table = await Table("services.AddProblemDetails(o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions[\"kioskId\"] = \"k-7\"); services.AddControllers();");

        Assert.All(table, line => Assert.Contains("kioskId,", line, StringComparison.Ordinal));
        Assert.Equal(ServiceFirst, table.Select(line => line.Replace("kioskId,", "", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_Writer_Of_The_Backends_Own_Registered_First_Writes_Every_Problem()
    {
        Assert.Equal(
            [
                "kiosk/flavor: 409 application/json status,writer=\"kiosk\"",
                "kiosk/validation: 422 application/json status,writer=\"kiosk\"",
                "kiosk/validation-400: 400 application/json status,writer=\"kiosk\"",
                "kiosk/typed-validation: 400 application/json status,writer=\"kiosk\"",
                "kiosk/poly: 409 application/json status,writer=\"kiosk\"",
                ModelValidation,
                "plain/flavor: 409 application/json status,writer=\"kiosk\"",
            ],
            await Table("services.AddSingleton<IProblemDetailsWriter, KioskWriter>(); services.AddControllers(); services.AddProblemDetails();"));
    }

    [Fact]
    public void Each_Call_Registers_Its_Writer_Once_And_The_Builder_None()
    {
        var lines = new List<string>();
        foreach (var (name, register) in new (string, Action<IServiceCollection>)[]
        {
            ("AddControllers", s => s.AddControllers()),
            ("AddControllersWithViews", s => s.AddControllersWithViews()),
            ("AddMvc", s => s.AddMvc()),
            ("AddMvcCore", s => s.AddMvcCore()),
            ("AddRazorPages", s => s.AddRazorPages()),
        })
        {
            var before = new ServiceCollection();
            before.AddProblemDetails();
            register(before);
            before.AddProblemDetails();
            var after = new ServiceCollection();
            register(after);
            after.AddProblemDetails();
            register(after);
            lines.Add($"{name}: before {WritersOf(before)}; after {WritersOf(after)}");
        }

        Assert.All(lines, line => Assert.EndsWith(": before DefaultProblemDetailsWriter,DefaultApiProblemDetailsWriter; after DefaultApiProblemDetailsWriter,DefaultProblemDetailsWriter", line, StringComparison.Ordinal));
        Assert.Equal("", WritersOf(Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder().Services));
        Assert.Equal("", WritersOf(Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder().Services));
        Assert.Equal("", WritersOf(Microsoft.AspNetCore.Builder.WebApplication.CreateEmptyBuilder(new Microsoft.AspNetCore.Builder.WebApplicationOptions()).Services));
    }

    /// <summary>
    /// Of the shared framework's extension methods on <c>IServiceCollection</c>, only
    /// <c>AddProblemDetails</c> and the ones that register MVC register a problem writer: called
    /// with the defaults of their optional parameters, a no-op delegate, a string, an empty
    /// configuration, a default value or null for each required one, and a generic one with a type
    /// of the test where its constraints allow it. A seventh in a new version of the framework fails
    /// this test, and the reading of #368 has to learn it.
    /// </summary>
    [Fact]
    public void In_The_Shared_Framework_Only_AddProblemDetails_And_MVC_Register_A_Writer()
    {
        var registering = new List<string>();
        var (called, generic, notCalled) = (0, 0, new List<string>());
        foreach (var directory in new[] { typeof(IProblemDetailsWriter).Assembly.Location, typeof(object).Assembly.Location }.Select(Path.GetDirectoryName).Distinct())
        {
            foreach (var file in Directory.EnumerateFiles(directory!, "*.dll"))
            {
                System.Reflection.Assembly assembly;
                try
                {
                    assembly = System.Reflection.Assembly.Load(System.Reflection.AssemblyName.GetAssemblyName(file));
                }
                catch (BadImageFormatException)
                {
                    continue;
                }
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (System.Reflection.ReflectionTypeLoadException e)
                {
                    types = [.. e.Types.OfType<Type>()];
                }
                foreach (var declared in types.Where(t => t.IsAbstract && t.IsSealed && t.IsPublic).SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)))
                {
                    var method = declared;
                    var parameters = method.GetParameters();
                    if (parameters.Length == 0 || parameters[0].ParameterType != typeof(IServiceCollection))
                        continue;
                    if (method.IsGenericMethodDefinition)
                    {
                        if (Constructed(method) is not { } constructed)
                        {
                            notCalled.Add($"{method.DeclaringType!.Name}.{method.Name}<>");
                            continue;
                        }
                        method = constructed;
                        parameters = method.GetParameters();
                        generic++;
                    }
                    var services = new ServiceCollection();
                    try
                    {
                        method.Invoke(null, [services, .. parameters.Skip(1).Select(Argument)]);
                    }
                    catch (System.Reflection.TargetInvocationException)
                    {
                        // What it registered before it threw still counts.
                    }
                    catch (ArgumentException)
                    {
                        notCalled.Add($"{method.DeclaringType!.Name}.{method.Name}");
                        continue;
                    }
                    called++;
                    if (services.Any(d => d.ServiceType == typeof(IProblemDetailsWriter)))
                        registering.Add($"{method.DeclaringType!.Name}.{method.Name}");
                }
            }
        }

        Assert.Equal(
            ["MvcCoreServiceCollectionExtensions.AddMvcCore", "MvcServiceCollectionExtensions.AddControllers", "MvcServiceCollectionExtensions.AddControllersWithViews", "MvcServiceCollectionExtensions.AddMvc", "MvcServiceCollectionExtensions.AddRazorPages", "ProblemDetailsServiceCollectionExtensions.AddProblemDetails"],
            registering.Distinct().Order(StringComparer.Ordinal));
        // How much the scan covers (ADR 0035, addendum for #368).
        Assert.True(called > 200 && generic > 70, $"called {called}, of them generic {generic}; not called: {notCalled.Count} ({string.Join(", ", notCalled.Distinct())})");
    }

    /// <summary>A class for the type parameters of the scan.</summary>
    public sealed class ScanService
    {
    }

    /// <summary>The method with <see cref="ScanService"/> or the constraint's own type for each type parameter, where the constraints allow it.</summary>
    private static System.Reflection.MethodInfo? Constructed(System.Reflection.MethodInfo method)
    {
        var arguments = new List<Type>();
        foreach (var parameter in method.GetGenericArguments())
        {
            var constraints = parameter.GetGenericParameterConstraints();
            // ScanService where every constraint allows it (another type parameter, which is ScanService
            // as well, or a base of it), otherwise the constraint's own class.
            var candidate = constraints.All(c => c.IsGenericParameter || c.IsAssignableFrom(typeof(ScanService)))
                ? typeof(ScanService)
                : constraints.Length == 1 && !constraints[0].ContainsGenericParameters && constraints[0].IsClass && !constraints[0].IsAbstract && !constraints[0].IsSealed
                    ? constraints[0]
                    : null;
            if (candidate is null)
                return null;
            arguments.Add(candidate);
        }
        try
        {
            return method.MakeGenericMethod([.. arguments]);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>An argument for a parameter of the scan.</summary>
    private static object? Argument(System.Reflection.ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        if (parameter.IsOptional)
            return parameter.DefaultValue is DBNull or System.Reflection.Missing ? (type.IsValueType ? Activator.CreateInstance(type) : null) : parameter.DefaultValue;
        if (typeof(Delegate).IsAssignableFrom(type) && type.GetMethod("Invoke") is { } invoke && !type.ContainsGenericParameters)
        {
            var arguments = invoke.GetParameters().Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType)).ToArray();
            System.Linq.Expressions.Expression body = invoke.ReturnType == typeof(void)
                ? System.Linq.Expressions.Expression.Empty()
                : System.Linq.Expressions.Expression.Default(invoke.ReturnType);
            return System.Linq.Expressions.Expression.Lambda(type, body, arguments).Compile();
        }
        if (type == typeof(string))
            return "kiosk";
        if (type == typeof(Microsoft.Extensions.Configuration.IConfiguration))
            return new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }

    private static string WritersOf(IServiceCollection services)
        => string.Join(",", services.Where(d => d.ServiceType == typeof(IProblemDetailsWriter)).Select(d => d.ImplementationType?.Name ?? "?"));
}
