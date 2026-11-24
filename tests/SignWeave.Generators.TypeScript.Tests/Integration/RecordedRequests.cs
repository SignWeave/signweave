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
/// client in Node with an adapter that prints each request instead of sending it, and the test
/// sends what was printed to a backend hosted in memory. The backend is a source file of the .NET
/// generator's tests, compiled into this assembly and embedded, so the client is generated from
/// the very source that is hosted.
/// </summary>
internal static class RecordedRequests
{
    /// <summary>
    /// <c>recorder.ts</c>: an adapter that prints one JSON line per request and answers every
    /// call with an empty JSON array.
    /// </summary>
    public const string Recorder = """
        import type { HttpAdapter } from "./runtime/http-adapter";

        export const adapter: HttpAdapter = {
            async request(input) {
                const form: [string, string][] = [];
                if (input.body instanceof FormData) input.body.forEach((value, key) => form.push([key, String(value)]));
                console.log(JSON.stringify({ method: input.method, path: input.path, query: input.query ?? {}, form }));
                return { status: 200, headers: { get: () => "application/json" }, text: async () => "[]", blob: async () => new Blob() };
            },
        };
        """;

    /// <summary>Generates the TypeScript client for an embedded backend source.</summary>
    public static IReadOnlyList<EmittedFile> Generate(string resource)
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

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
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

/// <summary>A request as a generated TypeScript client hands it to its adapter.</summary>
internal sealed record RecordedRequest(
    string Method, string Path, IReadOnlyList<KeyValuePair<string, string>> Query, IReadOnlyList<KeyValuePair<string, string>> Form)
{
    /// <summary>
    /// The path with the query, written the way the quickstart's adapter writes it: one
    /// <c>key=value</c> pair per value, both percent-encoded.
    /// </summary>
    public string Url => Query.Count == 0
        ? Path
        : Path + "?" + string.Join("&", Query.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    public static RecordedRequest Parse(string line)
    {
        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        var query = new List<KeyValuePair<string, string>>();
        foreach (var property in root.GetProperty("query").EnumerateObject())
        {
            // A string is one value, an array one value per element.
            if (property.Value.ValueKind == JsonValueKind.Array)
                query.AddRange(property.Value.EnumerateArray().Select(value => KeyValuePair.Create(property.Name, value.GetString()!)));
            else
                query.Add(KeyValuePair.Create(property.Name, property.Value.GetString()!));
        }
        var form = root.GetProperty("form").EnumerateArray().Select(pair => KeyValuePair.Create(pair[0].GetString()!, pair[1].GetString()!)).ToList();
        return new RecordedRequest(root.GetProperty("method").GetString()!, root.GetProperty("path").GetString()!, query, form);
    }

    /// <summary>Sends the request and returns the strings the action answers.</summary>
    public async Task<string[]> SendAsync(HttpClient http)
    {
        using var request = new HttpRequestMessage(new HttpMethod(Method), Url);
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
