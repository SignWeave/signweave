using System.Reflection;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// The .NET client generated from an <see cref="InlineBackend"/>'s source and compiled in
/// memory, with what a test needs to call it against the hosted backend: the methods a client
/// class has, and for a call the request it sent and what the backend answered.
/// </summary>
internal sealed class InlineDotNetClient
{
    private readonly Assembly _assembly;

    private InlineDotNetClient(Assembly assembly, IReadOnlyList<EmittedFile> files, IReadOnlyList<SignWeaveDiagnostic> diagnostics)
    {
        _assembly = assembly;
        Files = files;
        Diagnostics = diagnostics;
    }

    public IReadOnlyList<EmittedFile> Files { get; }

    /// <summary>What the extractor reported for the backend.</summary>
    public IReadOnlyList<SignWeaveDiagnostic> Diagnostics { get; }

    /// <summary><c>Rest/RestClients.cs</c>.</summary>
    public string RestClients => Files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents;

    /// <param name="source">The backend.</param>
    /// <param name="config">The <c>signweave.yaml</c> of the backend, for what it has to say itself.</param>
    /// <param name="validationArm">
    /// Whether the operations get the 400 arm of <c>[ApiController]</c>'s model validation
    /// (ADR 0035). Most backends here are about what a client sends, and their operations keep
    /// the result their action declares.
    /// </param>
    /// <param name="symbols">The preprocessor symbols the generated client is compiled with, e.g. those of a modern target framework.</param>
    public static InlineDotNetClient Generate(string source, SignWeaveConfig? config = null, bool validationArm = false, IReadOnlyList<string>? symbols = null)
    {
        if (!validationArm)
            config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config);
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = config,
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
        });
        var assembly = GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Forms.cs" or "FileResponse.cs" or "Rest/RestClients.cs" || f.RelativePath.StartsWith("Internal/", StringComparison.Ordinal)), symbols);
        return new InlineDotNetClient(assembly, files, extraction.Diagnostics);
    }

    /// <summary>The names of the methods the client class declares to call operations, sorted, e.g. <c>GetAsync</c>.</summary>
    public string[] Methods(string client)
        => ClientType(client).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType != typeof(Uri)).Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The names of the methods that give an operation's URL (#272), sorted, e.g. <c>GetUrl</c>.</summary>
    public string[] UrlMethods(string client)
        => ClientType(client).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == typeof(Uri)).Select(m => m.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The names of the method's parameters, without the cancellation token.</summary>
    public string[] Parameters(string client, string method)
        => ClientType(client).GetMethod(method)!.GetParameters().SkipLast(1)
            .Select(p => (p.HasDefaultValue ? "[" : "") + p.Name + (p.HasDefaultValue ? "]" : "")).ToArray();

    /// <summary>An instance of a generated record, e.g. a request body.</summary>
    public object Create(string type, params object?[] arguments)
        => Activator.CreateInstance(_assembly.GetTypes().Single(t => t.Name == type), arguments)!;

    /// <summary>A member of a generated enum.</summary>
    public object Value(string type, string member)
        => Enum.Parse(_assembly.GetTypes().Single(t => t.IsEnum && t.Name == type), member);

    /// <summary>
    /// Calls a method of a generated client against the backend. Returns the request it sent
    /// and the answer, e.g. <c>GET /things/1 → Things.Get</c>; a method without a result has
    /// no answer.
    /// </summary>
    public async Task<string> CallAsync(InlineBackend backend, string client, string method, params object?[] arguments)
    {
        var recorder = new Recorder(backend.CreateHandler());
        using var http = new HttpClient(recorder) { BaseAddress = new Uri("http://localhost/") };
        var type = ClientType(client);
        var target = type.GetMethod(method) ?? throw new MissingMethodException(client, method);
        var task = (Task)target.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        var result = task.GetType().GetProperty("Result") is { } property && target.ReturnType.IsGenericType ? property.GetValue(task) : null;
        return result is null ? recorder.Sent! : $"{recorder.Sent} → {Describe(result)}";
    }

    /// <summary>
    /// Calls a method of a generated client against the backend. Returns the request it sent
    /// and the value the method returned, for a test that looks into it.
    /// </summary>
    public async Task<(string Sent, object? Result)> ResultAsync(InlineBackend backend, string client, string method, params object?[] arguments)
    {
        var recorder = new Recorder(backend.CreateHandler());
        using var http = new HttpClient(recorder) { BaseAddress = new Uri("http://localhost/") };
        var type = ClientType(client);
        var target = type.GetMethod(method) ?? throw new MissingMethodException(client, method);
        var task = (Task)target.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        return (recorder.Sent!, target.ReturnType.IsGenericType ? task.GetType().GetProperty("Result")!.GetValue(task) : null);
    }

    /// <summary>A generated type, e.g. an enum.</summary>
    public Type Type(string name) => _assembly.GetTypes().Single(t => t.Name == name);

    /// <summary>Calls a method of a generated client against the backend and returns its result as it is.</summary>
    public async Task<object?> ValueAsync(InlineBackend backend, string client, string method, params object?[] arguments)
        => (await ResultAsync(backend, client, method, arguments)).Result;

    /// <summary>
    /// Calls a method of a generated client with an <see cref="HttpClient"/> of the test's own,
    /// e.g. one with default request headers, and returns the value the method returned.
    /// </summary>
    public async Task<object?> ResultAsync(HttpClient http, string client, string method, params object?[] arguments)
    {
        var type = ClientType(client);
        var target = type.GetMethod(method) ?? throw new MissingMethodException(client, method);
        var task = (Task)target.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        return target.ReturnType.IsGenericType ? task.GetType().GetProperty("Result")!.GetValue(task) : null;
    }

    /// <summary>Calls a method of a generated client with an <see cref="HttpClient"/> of the test's own.</summary>
    public async Task SendAsync(HttpClient http, string client, string method, params object?[] arguments)
    {
        var type = ClientType(client);
        var target = type.GetMethod(method) ?? throw new MissingMethodException(client, method);
        await (Task)target.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
    }

    /// <summary>
    /// The backend's answer: the strings, and for the arm of a multi-status result its type in
    /// front, e.g. <c>OrdersFindResult.Ok Find()</c>.
    /// </summary>
    private static string Describe(object result)
    {
        if (result is string[] answers)
            return string.Join(",", answers);

        var type = result.GetType();
        return type.GetProperty("Value")?.GetValue(result) is string[] body
            ? $"{type.DeclaringType?.Name}.{type.Name} {string.Join(",", body)}"
            : result.ToString()!;
    }

    private Type ClientType(string client) => _assembly.GetTypes().Single(t => t.IsClass && t.Name == client);

    private sealed class Recorder(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent = $"{request.Method} {request.RequestUri!.PathAndQuery}";
            // The headers of the request itself, behind the URL, e.g. [X-Tenant: acme].
            foreach (var header in request.Headers)
                Sent += $" [{header.Key}: {string.Join(" | ", header.Value)}]";
            // A form is shown behind the URL, e.g. {Page=2&file=@a.bin}: a file by its name.
            if (request.Content is MultipartFormDataContent form)
            {
                var parts = new List<string>();
                foreach (var part in form)
                {
                    var disposition = part.Headers.ContentDisposition!;
                    parts.Add(disposition.Name!.Trim('"') + "=" + (disposition.FileName is { } file ? "@" + file.Trim('"') : await part.ReadAsStringAsync(cancellationToken)));
                }
                Sent += " {" + string.Join("&", parts) + "}";
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
