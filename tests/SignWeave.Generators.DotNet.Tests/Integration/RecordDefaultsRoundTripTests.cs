using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #223: a member the caller of the generated .NET client leaves out arrives at a real
/// <c>[ApiController]</c> as if its key had been left out of the request, in a JSON body and in
/// a query: the server has its own default, constant or computed. The backend is
/// <c>DefaultsEcho.DefaultsController</c>, hosted in memory; the client is generated from its
/// source and compiled in-process. Each test compares what the client's call leads to with what a
/// hand-written request without the keys leads to (<see cref="RecordDefaultsPremiseTests"/>).
/// </summary>
public sealed class RecordDefaultsRoundTripTests : IDisposable
{
    private static readonly Lazy<Assembly> Client = new(() => Compile(Generate(whenWritingNull: false)));

    private static readonly Lazy<Assembly> ClientForWhenWritingNull = new(() => Compile(Generate(whenWritingNull: true)));

    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-defaults-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outputDir))
                Directory.Delete(_outputDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort; a failure to clean up must not replace the test's own result.
        }
    }

    // ── A JSON body ──

    [Fact]
    public async Task A_Positional_Record_Built_With_What_Must_Be_Given_Arrives_Like_A_Body_With_Only_That_Key()
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        var arrived = await backend.Call("SendFilterAsync", backend.New("Filter", ("Name", "n")));

        Assert.Equal(await RecordDefaultsPremiseTests.Post(backend.Http, "/defaults/filter", """{"name":"n"}"""), arrived);
        // The server's own defaults, also where they are not null: nothing was sent for them.
        Assert.Equal("""{"Name":"n","Text":null,"Page":1,"MaybeZero":0,"MaybeFalse":false,"Hint":"none","Mood":1,"MaybeMood":1}""", arrived);
    }

    [Fact]
    public async Task A_Class_Built_With_What_Must_Be_Given_Keeps_The_Servers_Initializers_And_Its_Constructors_Value()
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        var arrived = await backend.Call("SendDraftAsync", backend.New("Draft", ("Title", "t"), ("Pinned", true), ("Tags", new List<string> { "a" })));

        Assert.Equal(await RecordDefaultsPremiseTests.Post(backend.Http, "/defaults/draft", """{"title":"t","pinned":true,"tags":["a"]}"""), arrived);
        Assert.Equal("""{"Title":"t","Pinned":true,"Tags":["a"],"Note":null,"Size":20,"Limit":5,"At":"2000-01-02T03:04:05Z","Made":"constructor"}""", arrived);
    }

    [Fact]
    public async Task Values_That_Are_Given_Arrive()
    {
        await using var backend = await Backend.StartAsync(Client.Value);
        var mood = Enum.Parse(backend.Type("Mood"), "Calm");

        var arrived = await backend.Call("SendFilterAsync", backend.New(
            "Filter", ("Name", "n"), ("Text", "t"), ("Page", 3), ("MaybeZero", 7), ("MaybeFalse", true), ("Hint", "h"), ("Mood", mood), ("MaybeMood", mood)));

        Assert.Equal("""{"Name":"n","Text":"t","Page":3,"MaybeZero":7,"MaybeFalse":true,"Hint":"h","Mood":0,"MaybeMood":0}""", arrived);
    }

    [Fact]
    public async Task A_Member_Before_One_That_Must_Be_Given_Is_Sent_As_It_Is_Also_When_It_Is_Null()
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        // First has no default and no rule about null: the server gets the null, not "first".
        var arrived = await backend.Call("SendPairAsync", backend.New("Pair", ("First", null), ("Second", "s")));

        Assert.Equal("""{"First":null,"Second":"s","Third":null}""", arrived);
    }

    [Fact]
    public async Task A_Derived_Record_Arrives_With_Its_Bases_Members()
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        var arrived = await backend.Call("SendDetailAsync", backend.New("Detail", ("Id", 1), ("Remark", "r"), ("Name", "n")));

        Assert.Equal(await RecordDefaultsPremiseTests.Post(backend.Http, "/defaults/detail", """{"id":1,"remark":"r","name":"n"}"""), arrived);
        Assert.Contains("\"Level\":2", arrived);
        // By position, as a caller wrote it before records had defaults.
        var detail = backend.Type("Detail").GetConstructors().Single().Invoke([1, "r", "n", 5]);
        Assert.Equal(
            await RecordDefaultsPremiseTests.Post(backend.Http, "/defaults/detail", """{"id":1,"remark":"r","name":"n","level":5}"""),
            await backend.Call("SendDetailAsync", detail));
    }

    // ── A query ──

    [Fact]
    public async Task A_Query_Object_Built_With_What_Must_Be_Given_Arrives_Like_A_Query_With_Only_That_Key()
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        var arrived = await backend.Call("FindFilterAsync", backend.New("Filter", ("Name", "n")));

        Assert.Equal(await RecordDefaultsPremiseTests.Get(backend.Http, "/defaults/filter?Name=n"), arrived);
        Assert.Equal("""{"Name":"n","Text":null,"Page":1,"MaybeZero":0,"MaybeFalse":false,"Hint":"none","Mood":1,"MaybeMood":1}""", arrived);
    }

    [Fact]
    public async Task A_Class_As_A_Query_Object_Is_Accepted_And_Keeps_The_Servers_Defaults()
    {
        // A Title with a default of "" would be sent as "Title=", which the server refuses
        // (RecordDefaultsPremiseTests). It is an argument, and a caller gives it a text.
        await using var backend = await Backend.StartAsync(Client.Value);

        var arrived = await backend.Call("FindDraftAsync", backend.New("Draft", ("Title", "t"), ("Pinned", false), ("Tags", new List<string>())));

        Assert.Equal("""{"Title":"t","Pinned":false,"Tags":[],"Note":null,"Size":20,"Limit":5,"At":"2000-01-02T03:04:05Z","Made":"constructor"}""", arrived);
    }

    // ── What the client reads ──

    [Theory]
    [InlineData("ReadFilterAsync", "Filter")]
    [InlineData("ReadDraftAsync", "Draft")]
    [InlineData("ReadDetailAsync", "Detail")]
    [InlineData("ReadPairAsync", "Pair")]
    public async Task What_The_Server_Writes_Is_Read_And_Sent_Back_As_It_Was(string read, string type)
    {
        await using var backend = await Backend.StartAsync(Client.Value);

        var received = await backend.Invoke(read);
        var arrived = await backend.Call($"Send{type}Async", received);

        // The server ends up with what it wrote. A null it wrote for a member at the end is not
        // sent back; for these values the server's own default there is null as well.
        var written = await backend.Http.GetStringAsync(Route(read));
        Assert.Equal(await RecordDefaultsPremiseTests.Post(backend.Http, $"/defaults/{type.ToLowerInvariant()}", written), arrived);
    }

    private static string Route(string read) => "/defaults/echo" + read switch
    {
        "ReadFilterAsync" => "",
        _ => "/" + read["Read".Length..^"Async".Length].ToLowerInvariant(),
    };

    // ── WhenWritingNull ──

    [Fact]
    public async Task Under_WhenWritingNull_A_Record_Is_Read_And_A_Last_Member_Can_Be_Left_Out()
    {
        await using var backend = await Backend.StartAsync(ClientForWhenWritingNull.Value, JsonIgnoreCondition.WhenWritingNull);

        // The server leaves out the null Remark; the client reads the record all the same.
        Assert.Equal("""{"name":"n","count":0}""", await backend.Http.GetStringAsync("/defaults/echo/tail"));
        dynamic tail = (await backend.Invoke("ReadTailAsync"))!;
        Assert.Null((string?)tail.Remark);
        dynamic plain = (await backend.Invoke("ReadPlainAsync"))!;
        Assert.Null((string?)plain.Remark);

        Assert.Equal("""{"Name":"n","Count":2,"Remark":null}""", await backend.Call("SendTailAsync", backend.New("Tail", ("Name", "n"), ("Count", 2))));
        // Plain's order is what it was: by position, Remark before Count.
        var byPosition = backend.Type("Plain").GetConstructors().Single().Invoke(["n", "r", 3]);
        Assert.Equal("""{"Name":"n","Remark":"r","Count":3}""", await backend.Call("SendPlainAsync", byPosition));
    }

    // ── netstandard2.0 ──

    [Fact(Timeout = 300_000)]
    public async Task The_Client_With_Defaults_And_The_Ignore_Attribute_Builds_On_All_Target_Frameworks()
    {
        await Task.Yield(); // genuinely async, so the timeout applies

        foreach (var file in Generate(whenWritingNull: false))
        {
            var path = Path.Combine(_outputDir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }

        var project = Path.Combine(_outputDir, "DefaultsEcho.Client.csproj");
        RunDotnetBuild(project, "netstandard2.0");
        RunDotnetBuild(project, "net10.0");
    }

    private static void RunDotnetBuild(string project, string targetFramework)
    {
        var start = new ProcessStartInfo("dotnet", $"build \"{project}\" --framework {targetFramework} --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{stderr.Result}");
    }

    // ── The backend and its client ──

    internal static string Contracts(IReadOnlyList<EmittedFile> files)
        => files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The client for <c>DefaultsEcho.cs</c>, as it is or with <c>WhenWritingNull</c> in its JSON options.</summary>
    internal static IReadOnlyList<EmittedFile> Generate(bool whenWritingNull)
    {
        // The usings an SDK project adds implicitly; the controller's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(RecordDefaultsRoundTripTests).Assembly.GetManifestResourceStream("DefaultsEcho.cs")
            ?? throw new InvalidOperationException("The embedded resource DefaultsEcho.cs is missing.");
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        if (whenWritingNull)
        {
            source = source.Replace(
                "// ignore-condition",
                "o.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;",
                StringComparison.Ordinal);
        }

        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "DefaultsEcho",
            [CSharpSyntaxTree.ParseText(source, parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "DefaultsEcho",
            Target = "dotnet",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "DefaultsEcho.Client",
            EmitBanner = false,
        });
    }

    private static Assembly Compile(IReadOnlyList<EmittedFile> files)
        => GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));

    private sealed class Backend : IAsyncDisposable
    {
        private readonly Microsoft.AspNetCore.Builder.WebApplication _app;
        private readonly Assembly _client;

        private Backend(Microsoft.AspNetCore.Builder.WebApplication app, Assembly client)
        {
            (_app, _client) = (app, client);
            Http = app.GetTestClient();
        }

        public HttpClient Http { get; }

        public static async Task<Backend> StartAsync(Assembly client, JsonIgnoreCondition condition = JsonIgnoreCondition.Never)
            => new(await RecordDefaultsPremiseTests.StartAsync(condition), client);

        public Type Type(string name) => _client.GetTypes().Single(t => t.Name == name);

        /// <summary>
        /// A generated record built the way a caller builds it who names the arguments given
        /// here and leaves the others out: those take the parameter's default, and a parameter
        /// without one that is not given fails the test.
        /// </summary>
        public object New(string name, params (string Name, object? Value)[] given)
        {
            var constructor = Type(name).GetConstructors().Single();
            Assert.All(given, g => Assert.Contains(constructor.GetParameters(), p => p.Name == g.Name));
            return constructor.Invoke([.. constructor.GetParameters().Select(p =>
                given.Any(g => g.Name == p.Name) ? given.Single(g => g.Name == p.Name).Value
                : p.HasDefaultValue ? p.DefaultValue
                : throw new InvalidOperationException($"{name} needs an argument for {p.Name}."))]);
        }

        /// <summary>Calls an action that answers the server's state, with one argument.</summary>
        public async Task<string> Call(string method, object? argument)
            => ((string[])(await Invoke(method, argument))!).Single();

        public async Task<object?> Invoke(string method, params object?[] arguments)
        {
            var type = Type("DefaultsClient");
            var client = Activator.CreateInstance(type, Http, null)!;
            var task = (Task)type.GetMethod(method)!.Invoke(client, [.. arguments, CancellationToken.None])!;
            await task;
            return GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task));
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await _app.DisposeAsync();
        }
    }
}
