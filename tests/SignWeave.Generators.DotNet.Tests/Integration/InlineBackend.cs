using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

// Xunit's types are written out: one of the projects this file is linked into has the namespace
// as a global using, where a using directive here would be flagged as unnecessary.
namespace SignWeave.Tests.Backends;

/// <summary>
/// A backend written as a string in a test: compiled in memory, hosted by a real ASP.NET Core
/// (TestServer), and handed to the extractor as the very compilation that is hosted. A test first
/// pins what the framework does with the source and then holds a generated client to it.
/// </summary>
/// <remarks>
/// Each backend is an assembly of its own, so one that the framework refuses to start, or whose
/// routes are ambiguous, does not disturb the backends of other tests. The source files that are
/// compiled into the test assembly itself (<c>*Echo.cs</c>) are all hosted together.
/// </remarks>
internal sealed class InlineBackend : IAsyncDisposable
{
    // The usings an SDK project adds implicitly.
    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is var name
                && (name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                    || name is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll" or "Microsoft.Net.Http.Headers.dll"))
            .Append(typeof(SignWeave.ClientRenameAttribute).Assembly.Location)
            // JWT bearer authentication is a package, not part of the shared framework: a test
            // project that references it lends it to its backends (#77).
            .Concat(Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll")
                .Where(path => Path.GetFileName(path) is var name
                    && (name == "Microsoft.AspNetCore.Authentication.JwtBearer.dll" || name.StartsWith("Microsoft.IdentityModel.", StringComparison.Ordinal))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList());

    // An assembly that is loaded from memory is not found by its name, which is how the
    // framework looks up a type that an attribute names as text: the converter of a
    // [TypeConverter]. The backends are handed out here.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Assembly> Loaded = new(StringComparer.Ordinal);

    static InlineBackend()
        => AppDomain.CurrentDomain.AssemblyResolve += (_, args) => Loaded.TryGetValue(args.Name, out var assembly) ? assembly : null;

    // The emitted images of backends that are no longer hosted, by their whole source text, so a
    // test that hosts the same source again (each row of a theory does) does not compile it
    // again (#279). An image is in here only while no host has it loaded: two backends that are
    // hosted at the same time always have assemblies of different names, which the lookup by name
    // above needs. Every host loads its image anew, into an assembly of its own, with its own
    // static state. Only an image that was emitted without errors is ever put back, so a source
    // that does not compile fails every test that hosts it. Backends that reference a library
    // are not kept: their image names the library's assembly of that one host.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentBag<byte[]>> FreeImages = new(StringComparer.Ordinal);

    private readonly WebApplication _app;

    /// <summary>The source and image this backend gives back to <see cref="FreeImages"/> when it is disposed; null for one with a library.</summary>
    private readonly (string Source, byte[] Image)? _reusable;

    private int _disposed;

    private InlineBackend(WebApplication app, bool listen, (string Source, byte[] Image)? reusable)
    {
        _app = app;
        _reusable = reusable;
        BaseUrl = listen ? app.Urls.First() : null;
        Http = BaseUrl is null ? app.GetTestClient() : new HttpClient { BaseAddress = new Uri(BaseUrl) };
    }

    /// <summary>Where the backend listens, e.g. <c>http://127.0.0.1:5123</c>; null for one that is hosted in memory only.</summary>
    public string? BaseUrl { get; }

    /// <summary>A client of the hosted backend.</summary>
    public HttpClient Http { get; }

    /// <summary>The address of the hosted backend, for a hub connection that is sent through <see cref="CreateHandler"/>.</summary>
    public Uri BaseAddress => _app.GetTestServer().BaseAddress;

    /// <summary>A handler that sends to the hosted backend, for a generated client's own <see cref="HttpClient"/>.</summary>
    public HttpMessageHandler CreateHandler() => BaseUrl is null ? _app.GetTestServer().CreateHandler() : new HttpClientHandler();

    /// <summary>
    /// What ApiExplorer says about the backend's actions, the framework's own description of
    /// its routes: one line per route, sorted, e.g. <c>GET api/items/{id}</c>, with
    /// <paramref name="detail"/> behind it. An action that answers every HTTP method has <c>ANY</c>.
    /// </summary>
    public string[] Describe(Func<Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription, string>? detail = null)
        => _app.Services.GetRequiredService<Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(group => group.Items)
            .Select(d => $"{d.HttpMethod ?? "ANY"} {d.RelativePath}{(detail is null ? "" : " " + detail(d))}".TrimEnd())
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Where the framework reads each parameter from, e.g. <c>id:Path item:Body</c>.</summary>
    public static string Sources(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(" ", description.ParameterDescriptions.Select(p => $"{p.Name}:{p.Source.Id}"));

    /// <summary>The statuses the action declares, e.g. <c>200,404</c>.</summary>
    public static string Statuses(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(",", description.SupportedResponseTypes.Select(r => r.StatusCode).Order());

    /// <summary>
    /// The authorization metadata of each action's endpoint, e.g. <c>Things.Get: authorize</c>,
    /// <c>anonymous</c> or <c>none</c>; sorted.
    /// </summary>
    public string[] Authorization()
        => _app.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .Select(endpoint => (
                Action: endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>(),
                Authorize: endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() is not null,
                Anonymous: endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null))
            .Where(e => e.Action is not null)
            .Select(e => $"{e.Action!.ControllerName}.{e.Action.ActionName}: {(e.Anonymous ? "anonymous" : e.Authorize ? "authorize" : "none")}")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The source as a compilation, for the extractor. It fails the test when the source has errors.</summary>
    /// <param name="source">The backend.</param>
    /// <param name="library">
    /// A project the backend references (<see cref="CompileLibrary"/>), as the workspace of the CLI
    /// hands it to the extractor: a compilation reference, whose source is at hand (#254).
    /// </param>
    public static CSharpCompilation Compile(string source, CSharpCompilation? library = null)
        => Compile("InlineBackend", source, library?.ToMetadataReference());

    /// <summary>
    /// The source as a compilation that references <paramref name="library"/> as an assembly: a
    /// package or a DLL, whose types the extractor reads from metadata, without their source.
    /// </summary>
    public static CSharpCompilation CompileWithAssembly(string source, string library)
    {
        using var image = new MemoryStream();
        var emitted = CompileLibrary(library).Emit(image);
        Xunit.Assert.True(emitted.Success, "The library could not be emitted:\n" + string.Join("\n", emitted.Diagnostics));
        return Compile("InlineBackend", source, MetadataReference.CreateFromImage(image.ToArray()));
    }

    /// <summary>A project a backend references, compiled like a backend.</summary>
    public static CSharpCompilation CompileLibrary(string source) => Compile("InlineLibrary", source, library: null);

    private static CSharpCompilation Compile(string name, string source, MetadataReference? library)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
        var compilation = CSharpCompilation.Create(
            name + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            library is null ? References.Value : [.. References.Value, library],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Xunit.Assert.True(errors.Count == 0, "The backend does not compile:\n" + string.Join("\n", errors));
        return compilation;
    }

    /// <summary>
    /// Hosts the controllers of the source. The framework reads the routes with the first
    /// request, so a backend it refuses fails there, not here.
    /// </summary>
    /// <param name="source">The backend.</param>
    /// <param name="configure">Changes the services after <c>AddControllers</c>, e.g. the MVC or the route options.</param>
    /// <param name="listen">
    /// Whether the backend listens on a free local port (<see cref="BaseUrl"/>), for a client
    /// that sends its requests itself, such as a script in Node. Otherwise it is hosted in memory.
    /// </param>
    /// <param name="library">The source of a project the backend references; it is loaded with the backend (#254).</param>
    /// <param name="ownRegistration">
    /// Whether <c>Startup.Configure</c> registers MVC itself, in an order of its own with other
    /// calls (#368): the host then calls nothing before it, and only hands MVC the backend's
    /// controllers afterwards (<c>AddMvcCore</c>, which adds nothing that is registered already).
    /// So it is for a backend with a static <c>Startup.CreateBuilder(string[] args)</c>, whose
    /// builder is hosted instead of one of the host's own.
    /// </param>
    /// <param name="ownMapping">The backend maps its controllers itself in <c>Startup.Map</c>, and the host does not (#475).</param>
    public static async Task<InlineBackend> HostAsync(string source, Action<IServiceCollection>? configure = null, bool listen = false, string? library = null, bool ownRegistration = false, bool ownMapping = false)
    {
        CSharpCompilation? referenced = null;
        if (library is not null)
        {
            referenced = CompileLibrary(library);
            using var libraryImage = new MemoryStream();
            var libraryEmitted = referenced.Emit(libraryImage);
            Xunit.Assert.True(libraryEmitted.Success, "The library could not be emitted:\n" + string.Join("\n", libraryEmitted.Diagnostics));
            var libraryAssembly = Assembly.Load(libraryImage.ToArray());
            Loaded[libraryAssembly.FullName!] = libraryAssembly;
        }

        byte[]? bytes = null;
        if (library is not null || !(FreeImages.TryGetValue(source, out var free) && free.TryTake(out bytes)))
        {
            using var image = new MemoryStream();
            var emitted = Compile(source, referenced).Emit(image);
            Xunit.Assert.True(emitted.Success, "The backend could not be emitted:\n" + string.Join("\n", emitted.Diagnostics));
            bytes = image.ToArray();
        }
        var assembly = Assembly.Load(bytes);
        Loaded[assembly.FullName!] = assembly;

        // A backend that creates its builder itself registers MVC itself (#368).
        var startup = assembly.GetTypes().SingleOrDefault(t => t.Name == "Startup");
        var builder = startup?.GetMethod("CreateBuilder")?.Invoke(null, [Array.Empty<string>()]) as WebApplicationBuilder;
        ownRegistration |= builder is not null;
        builder ??= WebApplication.CreateBuilder();
        if (listen)
            Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
        else
            builder.WebHost.UseTestServer();
        void Parts(ApplicationPartManager parts)
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(assembly));
        }
        if (!ownRegistration)
            builder.Services.AddControllers().ConfigureApplicationPartManager(Parts);
        // A backend registers its own services in a static Startup.Configure(IServiceCollection).
        startup?.GetMethod("Configure")?.Invoke(null, [builder.Services]);
        if (ownRegistration)
            builder.Services.AddMvcCore().ConfigureApplicationPartManager(Parts);
        configure?.Invoke(builder.Services);

        var app = builder.Build();
        if (!ownMapping)
            app.MapControllers();
        // A backend maps its hubs in a static Startup.Map(WebApplication).
        assembly.GetTypes().SingleOrDefault(t => t.Name == "Startup")?.GetMethod("Map")?.Invoke(null, [app]);
        await app.StartAsync();
        return new InlineBackend(app, listen, library is null ? (source, bytes) : null);
    }

    /// <summary>
    /// The status and the body the backend answers a request with, e.g. <c>200 Things.Get</c>;
    /// the status alone for an error, and the exception's type name when the application throws.
    /// </summary>
    public async Task<string> SendAsync(string method, string url, string? json = null, IEnumerable<KeyValuePair<string, string>>? headers = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        foreach (var (name, value) in headers ?? [])
            request.Headers.TryAddWithoutValidation(name, value);
        if (json is not null)
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        try
        {
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            // An error's body is a ProblemDetails document: the status says it all.
            return response.IsSuccessStatusCode ? $"{(int)response.StatusCode} {body}" : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The test server hands an exception of the application to the caller: an ambiguous
            // match, or a route the framework refuses when it reads the controllers.
            return e.GetType().Name;
        }
    }

    /// <summary><see cref="SendAsync"/> for a GET.</summary>
    public Task<string> GetAsync(string url) => SendAsync("GET", url);

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.DisposeAsync();
        // Given back once only, also when disposed twice: two hosts must never share an image.
        if (_reusable is (string source, byte[] image) && Interlocked.Exchange(ref _disposed, 1) == 0)
            FreeImages.GetOrAdd(source, _ => []).Add(image);
    }
}
