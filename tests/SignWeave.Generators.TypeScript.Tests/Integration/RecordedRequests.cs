using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// Takes a generated TypeScript client to a real ASP.NET Core model binder. A script calls the
/// client in Node through the HTTP adapter SignWeave ships, with a <c>fetch</c> that prints each
/// request instead of sending it, and the test sends what was printed to a backend hosted in
/// memory. The backend is a source file of the .NET generator's tests, compiled into this
/// assembly and embedded, so the client is generated from the very source that is hosted.
/// </summary>
internal static class RecordedRequests
{
    /// <summary>
    /// <c>recorder.ts</c>: the shipped adapter over a <c>fetch</c> that prints one JSON line per
    /// request and answers every call with an empty JSON array. The request is built as the
    /// platform builds it (<c>new Request</c>), so what the platform refuses fails here too: a
    /// body on GET, a header it does not allow. The URL is the one the platform would request.
    /// </summary>
    public const string Recorder = """
        import { createHttpAdapter } from "./runtime/http-client";

        globalThis.fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
            const request = new Request(input, init);
            const url = new URL(request.url);
            const form: [string, string][] = [];
            const sent = init?.body;
            if (sent instanceof FormData) sent.forEach((value, key) => form.push([key, String(value)]));
            const body = typeof sent === "string" ? sent : null;
            const headers: [string, string][] = [];
            request.headers.forEach((value, key) => {
                if (key !== "content-type") headers.push([key, value]);
            });
            console.log(JSON.stringify({ method: request.method, url: url.pathname + url.search, form, body, headers }));
            return new Response("[]", { status: 200, headers: { "content-type": "application/json" } });
        };

        export const adapter = createHttpAdapter({ baseUrl: "http://localhost" });
        """;

    /// <summary>Generates the TypeScript client for an embedded backend source.</summary>
    public static IReadOnlyList<EmittedFile> Generate(string resource, bool validationArm = false)
    {
        // The usings an SDK project adds implicitly; the backend's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(RecordedRequests).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The embedded resource {resource} is missing.");
        using var reader = new StreamReader(stream);

        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "Backend",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));
        return Generate(compilation, validationArm: validationArm);
    }

    /// <summary>Generates the TypeScript client for a backend that is a compilation already, e.g. an <c>InlineBackend</c>'s.</summary>
    /// <param name="compilation">The backend.</param>
    /// <param name="config">The backend's <c>signweave.yaml</c>.</param>
    /// <param name="validationArm">
    /// Whether the operations get the 400 arm of <c>[ApiController]</c>'s model validation
    /// (ADR 0035). Most backends here are about what a client sends, and their operations keep
    /// the result their action declares.
    /// </param>
    public static IReadOnlyList<EmittedFile> Generate(Compilation compilation, SignWeave.Config.SignWeaveConfig? config = null, bool validationArm = false)
    {
        if (!validationArm)
            config = TestConfig.WithoutValidationArm(config);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
            Config = config,
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    /// <summary>
    /// Runs <paramref name="script"/> (as <c>main.ts</c>, next to the generated files and
    /// <c>recorder.ts</c>) and returns the requests it printed, in order.
    /// </summary>
    public static IReadOnlyList<RecordedRequest> Record(IReadOnlyList<EmittedFile> files, string script)
    {
        var output = TypeScriptCheck.Run(
            [.. files.Select(file => (file.RelativePath, file.Contents)), ("recorder.ts", Recorder), ("main.ts", script)], "main.ts");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(RecordedRequest.Parse).ToList();
    }

    /// <summary>Hosts the controllers of this assembly in memory.</summary>
    public static async Task<WebApplication> HostAsync(Func<IServiceCollection, IMvcBuilder> addControllers)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        addControllers(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(RecordedRequests).Assembly));
        });

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}

/// <summary>A request as the shipped HTTP adapter hands it to <c>fetch</c>.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Url">The path with the query, as the platform would request it.</param>
/// <param name="Form">The values of a multipart form.</param>
/// <param name="Body">The JSON body as the client wrote it; null for a request without one.</param>
internal sealed record RecordedRequest(string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> Form, string? Body = null)
{
    /// <summary>The request's headers as the platform holds them (lower-case names), without the content type.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The headers behind one another, e.g. <c>x-tenant: acme</c>.</summary>
    public string HeaderText => string.Join(", ", Headers.Select(h => $"{h.Key}: {h.Value}"));

    public static RecordedRequest Parse(string line)
    {
        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        var form = root.GetProperty("form").EnumerateArray().Select(pair => KeyValuePair.Create(pair[0].GetString()!, pair[1].GetString()!)).ToList();
        List<KeyValuePair<string, string>> headers = root.TryGetProperty("headers", out var sent)
            ? sent.EnumerateArray().Select(pair => KeyValuePair.Create(pair[0].GetString()!, pair[1].GetString()!)).ToList()
            : [];
        return new RecordedRequest(root.GetProperty("method").GetString()!, root.GetProperty("url").GetString()!, form, root.GetProperty("body").GetString()) { Headers = headers };
    }

    /// <summary>Sends the request and returns the strings the action answers.</summary>
    public async Task<string[]> SendAsync(HttpClient http)
    {
        using var request = new HttpRequestMessage(new HttpMethod(Method), Url);
        foreach (var (name, value) in Headers)
            request.Headers.TryAddWithoutValidation(name, value);
        if (Form.Count > 0)
        {
            var content = new MultipartFormDataContent();
            foreach (var (key, value) in Form)
                content.Add(new StringContent(value), key);
            request.Content = content;
        }

        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{Method} {Url} was answered with {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<string[]>(body)!;
    }
}
