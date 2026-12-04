using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #159, #32, ADR 0029: a value the generated client writes into the path or the query arrives
/// at a real ASP.NET Core action as the value that was passed, for every kind of value and for
/// parameters named like something the generated method declares itself.
/// </summary>
/// <remarks>
/// The backend is <c>UrlValueEcho.EchoController</c> in this assembly. It is hosted in memory,
/// and the client is generated from its source file and compiled in-process.
/// </remarks>
public sealed class UrlValueRoundTripTests : IClassFixture<UrlValueRoundTripTests.EchoBackend>
{
    private readonly EchoBackend _backend;

    public UrlValueRoundTripTests(EchoBackend backend) => _backend = backend;

    [Fact]
    public Task A_String() => AssertEchoes("OfTextAsync", "a b?c=d&e#f+g%", "x&y=z /é", new[] { "1 2", "3/4" }, v => v);

    [Fact]
    public Task A_Boolean() => AssertEchoes("OfFlagAsync", true, false, new[] { true, false }, v => v ? "true" : "false");

    [Fact]
    public Task An_Integer() => AssertEchoes("OfIntAsync", -12, int.MaxValue, new[] { 1, 2 }, v => v.ToString(Invariant));

    [Fact]
    public Task A_Long() => AssertEchoes("OfLongAsync", long.MinValue, 42L, new[] { 7L }, v => v.ToString(Invariant));

    [Fact]
    public Task A_Double() => AssertEchoes("OfDoubleAsync", 0.1 + 0.2, -1.5e-7, new[] { double.MaxValue }, v => v.ToString("R", Invariant));

    [Fact]
    public Task A_Decimal() => AssertEchoes("OfDecimalAsync", 1234.5678m, -0.000001m, new[] { 79228162514264337593543950335m }, v => v.ToString(Invariant));

    [Fact]
    public Task A_Guid()
        => AssertEchoes("OfGuidAsync", Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), Guid.Empty, new[] { Guid.Parse("11111111-2222-3333-4444-555555555555") }, v => v.ToString("D"));

    [Fact]
    public async Task An_Enum()
    {
        var size = _backend.Client.GetTypes().Single(t => t.Name == "Size");
        var small = Enum.Parse(size, "Small");
        var large = Enum.Parse(size, "Large");
        var list = Array.CreateInstance(size, 2);
        list.SetValue(large, 0);
        list.SetValue(small, 1);

        Assert.Equal(["Large", "Small", "Small", "Large", "Small"], await Call("OfSizeAsync", ("p", large), ("q", small), ("n", small), ("list", list)));
        Assert.Equal(["Small", "Large", "none"], await Call("OfSizeAsync", ("p", small), ("q", large), ("n", null), ("list", null)));
    }

    [Fact]
    public async Task An_Enum_Behind_A_Constraint_Only_A_Number_Satisfies_Is_Sent_As_Its_Number()
    {
        // "Large" does not match {p:int}; the request would be answered with 404.
        var size = _backend.Client.GetTypes().Single(t => t.Name == "Size");
        var small = Enum.Parse(size, "Small");
        var large = Enum.Parse(size, "Large");

        Assert.Equal(["Large", "Small"], await Call("OfSizeNumberAsync", ("p", large), ("n", small)));
        Assert.Equal(["Small", "none"], await Call("OfSizeNumberAsync", ("p", small), ("n", null)));
    }

    [Fact]
    public async Task A_Combination_Of_Flags_Is_Sent_As_Its_Number()
    {
        // The generated enum has no [Flags], so a combination has no name; binding reads the number.
        var marks = _backend.Client.GetTypes().Single(t => t.Name == "Marks");
        var both = Enum.ToObject(marks, 3);
        var read = Enum.Parse(marks, "Read");

        Assert.Equal(["Read, Starred", "Read", "Read, Starred"], await Call("OfMarksAsync", ("p", both), ("q", read), ("n", both), ("list", null)));
    }

    [Fact]
    public Task A_DateTime_Keeps_Its_Ticks_And_Its_Kind()
        => AssertEchoes(
            "OfMomentAsync",
            new DateTime(2026, 10, 10, 12, 30, 15, DateTimeKind.Utc).AddTicks(1234567),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified).AddTicks(1),
            new[] { new DateTime(1999, 12, 31, 23, 59, 59, DateTimeKind.Utc) },
            v => v.ToString("O", Invariant) + " " + v.Kind);

    [Fact]
    public async Task A_Local_DateTime_Arrives_As_The_Same_Instant_In_Utc()
    {
        // It is sent with its offset, and model binding converts a value with an offset to UTC.
        var local = new DateTime(2026, 7, 1, 12, 30, 15, DateTimeKind.Local).AddTicks(1234567);
        var utc = local.ToUniversalTime().ToString("O", Invariant) + " Utc";

        Assert.Equal([utc, utc, utc], await Call("OfMomentAsync", ("p", local), ("q", local), ("n", local), ("list", null)));
    }

    [Fact]
    public async Task A_Value_Has_The_Same_Text_Under_Any_Culture()
    {
        // de-DE writes 1234,5 and 10.10.2026; the server reads neither.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        try
        {
            await AssertEchoes("OfDoubleAsync", 1234.5, -0.25, new[] { 1e21 }, v => v.ToString("R", Invariant));
            await AssertEchoes("OfDecimalAsync", 1234.5678m, -0.5m, new[] { 1.1m }, v => v.ToString(Invariant));
            await AssertEchoes("OfMomentAsync", new DateTime(2026, 10, 10, 12, 30, 15, DateTimeKind.Utc), new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc), new[] { DateTime.UnixEpoch }, v => v.ToString("O", Invariant) + " " + v.Kind);
            await AssertEchoes("OfDayAsync", new DateOnly(2026, 10, 10), new DateOnly(2026, 3, 4), new[] { new DateOnly(2000, 1, 1) }, v => v.ToString("O", Invariant));
            await AssertEchoes("OfTimeAsync", new TimeOnly(12, 30, 15, 500), new TimeOnly(1, 2, 3), new[] { TimeOnly.MaxValue }, v => v.ToString("O", Invariant));
            await AssertEchoes("OfSpanAsync", new TimeSpan(1, 2, 3, 4, 567), TimeSpan.FromMilliseconds(1.5), new[] { TimeSpan.Zero }, v => v.ToString("c", Invariant));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public Task A_DateTimeOffset_Keeps_Its_Ticks_And_Its_Offset()
        => AssertEchoes(
            "OfInstantAsync",
            new DateTimeOffset(2026, 10, 10, 12, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234567),
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromMinutes(-150)),
            new[] { DateTimeOffset.UnixEpoch },
            v => v.ToString("O", Invariant));

    [Fact]
    public Task A_DateOnly() => AssertEchoes("OfDayAsync", new DateOnly(2026, 10, 10), new DateOnly(1, 1, 1), new[] { new DateOnly(9999, 12, 31) }, v => v.ToString("O", Invariant));

    [Fact]
    public Task A_TimeOnly_Keeps_Its_Seconds_And_Fractions()
        => AssertEchoes("OfTimeAsync", new TimeOnly(12, 30, 15).Add(TimeSpan.FromTicks(1234567)), new TimeOnly(23, 59, 59), new[] { TimeOnly.MinValue }, v => v.ToString("O", Invariant));

    [Fact]
    public Task A_TimeSpan() => AssertEchoes("OfSpanAsync", new TimeSpan(1, 2, 3, 4, 567), TimeSpan.FromTicks(-1), new[] { TimeSpan.Zero }, v => v.ToString("c", Invariant));

    [Fact]
    public async Task A_Uri_Is_Sent_As_Written()
    {
        // The path value has no "/": ASP.NET Core does not decode %2F in a route value (ADR 0028).
        var p = new Uri("read me.txt?x", UriKind.Relative);
        var q = new Uri("https://example.org/a b?x=1&y=2#frag");

        Assert.Equal([p.OriginalString, q.OriginalString, q.OriginalString], await Call("OfLinkAsync", ("p", p), ("q", q), ("n", q)));
        Assert.Equal([p.OriginalString, q.OriginalString, "none"], await Call("OfLinkAsync", ("p", p), ("q", q), ("n", null)));
    }

    [Fact]
    public async Task Bytes_Are_Sent_As_Base64()
    {
        // Base64 of the path value has no "/", for the same reason as above.
        byte[] p = [1, 2, 3, 4, 5];
        byte[] q = [0xFB, 0xFF, 0xFE, 0x00];

        Assert.Equal(["0102030405", "FBFFFE00", "FBFFFE00"], await Call("OfBytesAsync", ("p", p), ("q", q), ("n", q)));
        Assert.Equal(["0102030405", "FBFFFE00", "none"], await Call("OfBytesAsync", ("p", p), ("q", q), ("n", null)));
    }

    [Fact]
    public async Task Parameters_Named_Like_The_Methods_Own_Locals_And_Keywords_Reach_Their_Action()
    {
        // CS0136/CS0841 for query, url, request, response, content, stream; a second "ct"; and
        // event, class and await need an @ in the generated method.
        var names = new[] { "path", "query", "url", "request", "response", "content", "stream", "ct", "event", "class", "await" };

        var echoed = await Call("NamesAsync", names.Select(name => (name, (object?)("value of " + name))).ToArray());

        Assert.Equal(names.Select(name => "value of " + name), echoed);
    }

    [Fact]
    public async Task A_Parameter_Named_Body_Does_Not_Collide_With_The_Request_Body()
    {
        var note = Activator.CreateInstance(_backend.Client.GetTypes().Single(t => t.Name == "Note"), "the note")!;

        var echoed = await Call("NamesWithBodyAsync", ("body", "b"), ("content", "c"), ("request", "r"), ("response", "s"), ("Note", note));

        Assert.Equal(["b", "c", "r", "s", "the note"], echoed);
    }

    private static readonly System.Globalization.CultureInfo Invariant = System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>
    /// Calls the action with a path value, a query value, an optional query value and a query
    /// list, once with all of them and once without the optional ones.
    /// </summary>
    private async Task AssertEchoes<T>(string method, T p, T q, T[] list, Func<T, string> text)
    {
        var all = await Call(method, ("p", p), ("q", q), ("n", q), ("list", list));
        Assert.Equal([text(p), text(q), text(q), .. list.Select(text)], all);

        var required = await Call(method, ("p", p), ("q", q), ("n", null), ("list", null));
        Assert.Equal([text(p), text(q), "none"], required);
    }

    /// <summary>
    /// Calls a method of the generated client. Arguments are given by parameter name; the request
    /// body is given by the name of its type, since its parameter name may have stepped aside.
    /// </summary>
    private async Task<string[]> Call(string method, params (string Name, object? Value)[] arguments)
    {
        var type = _backend.Client.GetTypes().Single(t => t.Name == "EchoClient");
        var client = Activator.CreateInstance(type, _backend.Http, null)!;
        var info = type.GetMethod(method) ?? throw new InvalidOperationException($"{method} was not generated.");

        var values = info.GetParameters().Select(parameter =>
        {
            if (parameter.ParameterType == typeof(CancellationToken))
                return CancellationToken.None;
            var byName = arguments.Where(a => a.Name == parameter.Name || a.Name == parameter.ParameterType.Name).ToList();
            return byName.Count == 1 ? byName[0].Value : throw new InvalidOperationException($"No argument for parameter '{parameter.Name}' of {method}.");
        }).ToArray();

        var task = (Task)info.Invoke(client, values)!;
        await task;
        return (string[])GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task))!;
    }

    /// <summary>The echo backend in memory, and the client generated for it.</summary>
    public sealed class EchoBackend : IAsyncLifetime
    {
        private WebApplication? _app;

        public HttpClient Http { get; private set; } = null!;

        public Assembly Client { get; } = GenerateClient();

        public async Task InitializeAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(UrlValueEcho.EchoController).Assembly));
            });

            _app = builder.Build();
            _app.MapControllers();
            await _app.StartAsync();
            Http = _app.GetTestClient();
        }

        public async Task DisposeAsync()
        {
            Http.Dispose();
            if (_app is not null)
                await _app.DisposeAsync();
        }

        private static Assembly GenerateClient()
        {
            // The usings an SDK project adds implicitly; the controller's file relies on them.
            const string ImplicitUsings = """
                global using System;
                global using System.Collections.Generic;
                global using System.Linq;
                global using System.Threading.Tasks;
                """;
            var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
            var compilation = CSharpCompilation.Create(
                "UrlValueEcho",
                [CSharpSyntaxTree.ParseText(ReadSource(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
                SampleBackendCompilation.BuildSharedReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(errors.Count == 0, "The echo backend does not compile for extraction:\n" + string.Join("\n", errors));

            var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "UrlValueEcho",
                Target = "dotnet",
                // These tests are about what the client sends: the operations keep the result their action declares.
                Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
            }).Model;
            var files = DotNetGenerator.Generate(model, new GeneratorOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                RootNamespace = "UrlValueEcho.Client",
                EmitBanner = false,
            });
            return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
        }

        private static string ReadSource()
        {
            using var stream = typeof(EchoBackend).Assembly.GetManifestResourceStream("UrlValueEcho.cs")
                ?? throw new InvalidOperationException("The embedded resource UrlValueEcho.cs is missing.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
