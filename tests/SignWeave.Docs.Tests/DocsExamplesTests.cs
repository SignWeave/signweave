using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;
using DotNetGenerator = SignWeave.Generators.DotNet.DotNetGenerator;
using DotNetOptions = SignWeave.Generators.DotNet.GeneratorOptions;
using TypeScriptGenerator = SignWeave.Generators.TypeScript.TypeScriptGenerator;
using TypeScriptOptions = SignWeave.Generators.TypeScript.GeneratorOptions;

namespace SignWeave.Docs.Tests;

/// <summary>
/// The code examples of the documentation (#184) are regions of the files under
/// <c>Examples/</c> and <c>Backend/</c>. This class makes them code that compiles and runs: it
/// generates the TypeScript and the .NET client for the two example backends, compiles the
/// examples against those clients, hosts the backends on a local port and runs every example
/// against them. <see cref="DocsSnippetTests"/> keeps the documentation equal to the regions.
/// </summary>
public sealed class DocsExamplesTests
{
    private const string Version = "0.1.0-test";

    /// <summary>The usings an SDK project adds implicitly; the backends and the examples rely on them.</summary>
    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    [TypeScriptFact]
    public async Task The_TypeScript_Examples_Compile_And_Run_Against_The_Example_Backends()
    {
        await using var app = await StartBackendsAsync();
        // The same backends behind a rule against CSRF (#357): for every path, and for every path but the hubs'.
        await using var csrf = await StartBackendsAsync(Notebook.CsrfRule.UseCsrfHeaderRule);
        await using var csrfWithoutHubs = await StartBackendsAsync(Notebook.CsrfRule.UseCsrfHeaderRuleWithoutHubs);
        await using var lighthouse = await StartLighthouseAsync();

        var files = new List<(string RelativePath, string Contents)>();
        files.AddRange(GenerateTypeScript("Notebook").Select(file => ("generated/" + file.RelativePath, file.Contents)));
        files.AddRange(GenerateTypeScript("Reporting").Select(file => ("generated-reporting/" + file.RelativePath, file.Contents)));
        files.AddRange(GenerateTypeScript("Lighthouse").Select(file => ("generated-lighthouse/" + file.RelativePath, file.Contents)));
        files.AddRange(Examples("typescript/"));
        files.Add(("backend-url.ts", $"""
            export const backendUrl = "{app.Urls.First()}";
            export const csrfBackendUrl = "{csrf.Urls.First()}";
            export const csrfWithoutHubsBackendUrl = "{csrfWithoutHubs.Urls.First()}";
            export const lighthouseBackendUrl = "{lighthouse.Urls.First()}";

            """));

        var output = TypeScriptCheck.Run(files, "run-examples.ts");

        // What the script prints last; a failed example ends it before that.
        Assert.Contains("ALL EXAMPLES RAN", output);
        // The antiforgery token: with the writing request of the example only.
        Assert.Equal(["POST /session X-XSRF-TOKEN: token+1"], app.Services.GetRequiredService<CsrfHeaderLog>());
    }

    [Fact]
    public async Task The_DotNet_Examples_Compile_And_Run_Against_The_Example_Backends()
    {
        await using var app = await StartBackendsAsync();
        // The same backends behind a rule against CSRF (#357), the hubs' paths included.
        await using var csrf = await StartBackendsAsync(Notebook.CsrfRule.UseCsrfHeaderRule);
        await using var lighthouse = await StartLighthouseAsync();

        // The clients in one assembly. Each brings the same file of global usings; one is enough.
        var trees = GenerateDotNet("Notebook").Concat(GenerateDotNet("Reporting")).Concat(GenerateDotNet("Lighthouse"))
            .Where(file => file.RelativePath.EndsWith(".cs", StringComparison.Ordinal))
            .Select(file => (file.RelativePath, file.Contents))
            .DistinctBy(file => file.RelativePath == "Internal/GlobalUsings.cs" ? file.RelativePath : file.Contents)
            .Concat(Examples("dotnet/"))
            .Append((RelativePath: "ImplicitUsings.cs", Contents: ImplicitUsings))
            .Select(file => CSharpSyntaxTree.ParseText(file.Item2, new CSharpParseOptions(LanguageVersion.CSharp12), file.Item1))
            .ToList();
        var examples = Compile(trees, [.. PlatformReferences(), MetadataReference.CreateFromFile(typeof(HubConnection).Assembly.Location)]);

        var run = examples.GetType("DocsExamples.RunExamples", throwOnError: true)!.GetMethod("RunAsync")!;
        var ran = await (Task<string>)run.Invoke(null, [new Uri(app.Urls.First()), new Uri(csrf.Urls.First()), new Uri(lighthouse.Urls.First())])!;

        Assert.Equal("ALL EXAMPLES RAN", ran);
        // The query the guide shows for the query object.
        Assert.Contains("/notes?Text=mil&Color=Yellow&Tags=home&Tags=urgent&Page=1&PageSize=50", app.Services.GetRequiredService<RequestLog>());
        // The handler against CSRF: its header goes with the writing requests only, the hub's negotiation included.
        Assert.Empty(app.Services.GetRequiredService<CsrfHeaderLog>());
        Assert.Equal(
            ["POST /hubs/notes/negotiate X-CSRF-Protection: 1", "POST /session X-CSRF-Protection: 1"],
            csrf.Services.GetRequiredService<CsrfHeaderLog>().Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>Both example backends in one host on a free local port, behind <paramref name="rule"/> where one is given.</summary>
    private static async Task<WebApplication> StartBackendsAsync(Action<IApplicationBuilder>? rule = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        Notebook.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(Notebook.Startup).Assembly));
        });
        Reporting.Startup.AddBackend(builder.Services);
        builder.Services.AddSingleton<RequestLog>();
        builder.Services.AddSingleton<CsrfHeaderLog>();

        var app = builder.Build();
        // What the examples request, for the test of what the documentation says is sent.
        app.Use((context, next) =>
        {
            app.Services.GetRequiredService<RequestLog>().Add(context.Request.Path + context.Request.QueryString);
            foreach (var name in (string[])["X-CSRF-Protection", "X-XSRF-TOKEN"])
            {
                if (context.Request.Headers.TryGetValue(name, out var value))
                    app.Services.GetRequiredService<CsrfHeaderLog>().Add($"{context.Request.Method} {context.Request.Path} {name}: {value}");
            }
            return next(context);
        });
        // For the example of onResponse (#369): after /test/change-context the next request is a 409
        // with a code of the backend's own, as a backend answers when the context of the session
        // has changed elsewhere (another tab chose another notebook).
        var contextChanged = new[] { false };
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/test/change-context")
            {
                contextChanged[0] = true;
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            if (contextChanged[0])
            {
                contextChanged[0] = false;
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(
                    new { title = "The notebook has changed.", status = 409, code = "session-context-changed" }, options: null, contentType: "application/problem+json");
                return;
            }
            await next(context);
        });
        // For the example of a request started from onResponse (#391): between /test/forbid and
        // /test/allow every request is answered with 403, the status check too.
        var forbidden = new[] { false };
        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/test/forbid" || context.Request.Path == "/test/allow")
            {
                forbidden[0] = context.Request.Path == "/test/forbid";
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            if (forbidden[0])
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
        rule?.Invoke(app);
        Reporting.Startup.UseErrors(app);
        Notebook.Startup.UseBackend(app);
        // For the examples that renew a token: ends every access token, as time would.
        app.MapPost("/test/expire-tokens", (Notebook.TokenStore tokens) =>
        {
            tokens.ExpireAccessTokens();
            return Results.NoContent();
        });
        await app.StartAsync();
        return app;
    }

    /// <summary>
    /// The backend that marks the framework's problems (#358), in a host of its own: the member
    /// goes into every problem the host writes, and its controller alone.
    /// </summary>
    private static async Task<WebApplication> StartLighthouseAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        Lighthouse.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(Lighthouse.Startup).Assembly));
            parts.FeatureProviders.Remove(parts.FeatureProviders.OfType<ControllerFeatureProvider>().Single());
            parts.FeatureProviders.Add(new OnlyLighthouse());
        });

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private sealed class OnlyLighthouse : ControllerFeatureProvider
    {
        protected override bool IsController(System.Reflection.TypeInfo typeInfo) => typeInfo.AsType() == typeof(Lighthouse.LanternsController);
    }

    /// <summary>The <c>signweave.yaml</c> of an example backend, where it has one.</summary>
    private static Config.SignWeaveConfig? ConfigOf(string backend) => backend switch
    {
        // The member ProblemKinds writes (Backend/Lighthouse.cs), as responses.md shows it.
        "Lighthouse" => Config.ConfigLoader.Parse("""
            responses:
              problemDiscriminator:
                property: $type
                problem: problem
                validation: [validation]
            """),
        _ => null,
    };

    private static IReadOnlyList<Generators.TypeScript.EmittedFile> GenerateTypeScript(string backend)
        => TypeScriptGenerator.Generate(
            Extract(backend, "typescript"),
            new TypeScriptOptions { GeneratorVersion = Version, EmitBanner = false });

    private static IReadOnlyList<Generators.DotNet.EmittedFile> GenerateDotNet(string backend)
        => DotNetGenerator.Generate(
            Extract(backend, "dotnet"),
            new DotNetOptions { GeneratorVersion = Version, RootNamespace = backend + ".Client", EmitBanner = false });

    /// <summary>The model of an example backend, extracted from the source that is also hosted.</summary>
    private static Core.IR.Model Extract(string backend, string target)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            backend,
            [CSharpSyntaxTree.ParseText(Resource(backend + ".cs"), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            PlatformReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, $"{backend}.cs does not compile for extraction:\n" + string.Join("\n", errors));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = Version,
            SourceProjectName = backend,
            Target = target,
            Config = ConfigOf(backend),
        });
        if (backend == "Lighthouse")
        {
            // The contract modifier is not read: SW1004 for each of the two options, as
            // responses.md says. Nothing else.
            Assert.Equal(2, extraction.Diagnostics.Count);
            Assert.All(extraction.Diagnostics, d => Assert.Equal(("SW1004", "serialization.rest"), (d.Code, d.Subject)));
        }
        else
        {
            // The examples show a backend SignWeave has nothing to warn about.
            Assert.Empty(extraction.Diagnostics);
        }
        return extraction.Model;
    }

    private static Assembly Compile(IReadOnlyList<SyntaxTree> trees, IReadOnlyList<MetadataReference> references)
    {
        var compilation = CSharpCompilation.Create(
            "DocsExamples", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var assembly = new MemoryStream();
        var result = compilation.Emit(assembly);
        Assert.True(result.Success, "The examples do not compile against the generated client:\n"
            + string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(assembly.ToArray());
    }

    /// <summary>The shared frameworks of the test host: the base class library and ASP.NET Core.</summary>
    private static List<MetadataReference> PlatformReferences()
    {
        var platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("TRUSTED_PLATFORM_ASSEMBLIES is not set.");
        return platform.Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is var file
                && (file.StartsWith("System.", StringComparison.Ordinal)
                    || file.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                    || file.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
                    || file is "Microsoft.Net.Http.Headers.dll" or "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    }

    /// <summary>The embedded example files of one language, by file name.</summary>
    private static IEnumerable<(string RelativePath, string Contents)> Examples(string prefix)
        => typeof(DocsExamplesTests).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name => (name[prefix.Length..], Resource(name)));

    private static string Resource(string name)
    {
        using var stream = typeof(DocsExamplesTests).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The embedded resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>The path and query of every request the hosted backends received.</summary>
internal sealed class RequestLog : System.Collections.Concurrent.ConcurrentBag<string>;

/// <summary>Every header against CSRF the hosted backends received, e.g. <c>POST /session X-CSRF-Protection: 1</c>.</summary>
internal sealed class CsrfHeaderLog : System.Collections.Concurrent.ConcurrentBag<string>;
