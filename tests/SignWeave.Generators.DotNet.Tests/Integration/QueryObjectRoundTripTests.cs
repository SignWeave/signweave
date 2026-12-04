using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using QueryObjectEcho;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #29, ADR 0031: an object the generated .NET client is given for a <c>[FromQuery]</c>
/// parameter arrives at a real ASP.NET Core action as it was passed, and the client sends
/// exactly the request <see cref="QueryObjectCases"/> lists, which the TypeScript client is held
/// to as well.
/// </summary>
/// <remarks>
/// The backend is <c>QueryObjectEcho.QueryController</c> in this assembly. It is hosted in
/// memory, and the client is generated from its source file and compiled in-process.
/// </remarks>
public sealed class QueryObjectRoundTripTests : IClassFixture<QueryObjectRoundTripTests.Backend>
{
    private static readonly string[] Never = [];

    private readonly Backend _backend;

    public QueryObjectRoundTripTests(Backend backend) => _backend = backend;

    public static TheoryData<string> Labels => new(QueryObjectCases.All.Select(c => c.Label));

    [Theory]
    [MemberData(nameof(Labels))]
    public async Task A_Query_Object_Arrives_As_It_Was_Passed(string label)
    {
        var expected = QueryObjectCases.All.Single(c => c.Label == label);

        var echoed = await Call(label);

        Assert.Equal(expected.Url, _backend.LastUrl);
        Assert.Equal(expected.Echo, echoed);
    }

    [Fact]
    public async Task A_Null_For_A_Required_Query_Object_Sends_No_Key()
    {
        // The signature does not admit null, but nothing keeps a caller from passing it.
        Assert.Equal(["filter.Page=1", "filter.Order=Ascending"], await Invoke("ItemsAsync", ("filter", null)));
        Assert.Equal("/query/items", _backend.LastUrl);
    }

    [Fact]
    public async Task A_Struct_As_The_Object_Itself_Sends_No_Key()
    {
        // Model binding cannot bind it, whatever is sent: the action fails either way.
        await Record.ExceptionAsync(() => Invoke("AtPointAsync", ("point", New("Point", ("X", 1), ("Y", 2)))));

        Assert.Equal("/query/point", _backend.LastUrl);
    }

    private Task<string[]> Call(string label) => label switch
    {
        "values" => Invoke("ItemsAsync", ("filter", New(
            "ItemFilter",
            ("Text", "a b&c"), ("Page", 2), ("Size", 10), ("Order", "Descending"),
            ("Owner", Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301")), ("MinPrice", 1234.5m),
            ("Since", new DateTime(2026, 10, 10, 12, 30, 15, DateTimeKind.Utc).AddTicks(1234567)),
            ("Day", new DateOnly(2026, 10, 10)),
            ("CreatedAfter", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero))))),
        "nothing but what is never null" => Invoke("ItemsAsync", ("filter", Filter())),
        "an enum whose wire name is not its member name" => Invoke("ItemsAsync", ("filter", Filter(("Order", "Unsorted"), ("Orders", new[] { "Descending", "Unsorted" })))),
        "collections of values" => Invoke("ItemsAsync", ("filter", Filter(("Tags", new List<string> { "x", "y z" }), ("Marks", new List<string> { "m" })))),
        "nested objects" => Invoke("ItemsAsync", ("filter", Filter(
            ("Sort", New("Sorting", ("Field", "name"), ("Order", "Descending"))),
            ("Fixed", New("Sorting", ("Field", "f")))))),
        "explicit names" => Invoke("ItemsAsync", ("filter", Filter(("Search", "s"), ("MaxPrice", 9.5m), ("Reference", "r")))),
        "members that are not sent, and a dictionary, which is (#290)" => Invoke("ItemsAsync", ("filter", Filter(
            // What model binding never reads (Computed, Internal, and Secret with its [BindNever])
            // is no member of the record (ADR 0033).
            ("Sorts", new[] { New("Sorting", ("Field", "a")) }),
            ("Labels", new Dictionary<string, string> { ["k"] = "v" })))),
        "an optional object that is not passed" => Invoke("OptionalAsync", ("paging", null)),
        "an optional object" => Invoke("OptionalAsync", ("paging", New("Paging", ("Page", 3)))),
        "a parameter with an explicit name" => Invoke("NamedAsync", ("paging", New("Paging", ("Page", 2), ("Size", 5)))),
        "two objects with the same keys" => Invoke("TwoAsync", ("first", New("Paging", ("Page", 1))), ("second", New("Paging", ("Page", 2), ("Size", 5)))),
        "two objects with the same keys, the first one empty" => Invoke("TwoAsync", ("first", New("Paging")), ("second", New("Paging", ("Page", 2)))),
        "an object and a plain parameter with the same key" => Invoke("MixedAsync", ("paging", New("Paging", ("Size", 5))), ("page", 2), ("text", "t")),
        "a member with the parameter's name" => Invoke("SelfAsync", ("term", New("TermQuery", ("Term", "x"), ("Limit", 3)))),
        "a parameter with the name of another object's member" => Invoke(
            "CrossedAsync", ("sort", New("TermQuery", ("Term", "x"))), ("filter", Filter(("Sort", New("Sorting", ("Field", "name")))))),
        "a positional record" => Invoke("RangeAsync", ("range", New("DayRange", ("Start", new DateOnly(2026, 1, 1)), ("End", new DateOnly(2026, 1, 31)), ("Order", "Descending")))),
        "inherited members" => Invoke("DerivedAsync", ("search", New("PagedSearch", ("Text", "a"), ("Page", 2)))),
        "next to a path value and a plain query value" => Invoke("WithPathAsync", ("id", 7), ("paging", New("Paging", ("Page", 2))), ("order", "Descending")),
        "a positional record with a name on a property" => Invoke("PropertyNamedAsync", ("named", New("PropertyNamed", ("Search", "a"), ("Page", 2), ("Tag", "x")))),
        "a record that is read through its setters" => Invoke("SetterNamedAsync", ("named", New("SetterNamed", ("Search", "a"), ("Page", 2)))),
        "a byte array, structs and members with another source" => Invoke("PlacesAsync", ("region", "north"), ("place", New(
            "Place",
            ("Name", "n"), ("At", New("Point", ("X", 1), ("Y", 2))), ("Maybe", New("Point", ("X", 3), ("Y", 4))),
            ("Data", new byte[] { 1, 2, 3 }), ("Tenant", "t"), ("Region", "south")))),
        "a member that is not sent has the key of a plain parameter" => Invoke("VersionsAsync", ("item", New("Versioned", ("Name", "n"))), ("version", "1.2")),
        "a plain parameter with an explicit name next to an object" => Invoke("PlainNamedAsync", ("search", New("PagedSearch", ("Text", "a"))), ("text", "b")),
        "explicit names on a path parameter and on plain parameters" => Invoke(
            "LinesAsync", ("orderId", 5), ("term", "a"), ("count", 2), ("tags", new[] { "x", "y" }), ("trace", "t9")),
        "api: the explicit name is a placeholder, the own name is not" => Invoke("Sources.AAsync", ("orderId", 7)),
        "api: the own name is a placeholder, the explicit name is not" => Invoke("Sources.BAsync", ("id", 7)),
        "api: a route value under an explicit name" => Invoke("Sources.CAsync", ("orderId", 7)),
        "api: a query value under the name of a placeholder" => Invoke("Sources.DAsync", ("orderId", 7)),
        "api: two parameters read one query key" => Invoke("Sources.FAsync", ("p", 3)),
        "api: two parameters read one route value" => Invoke("Sources.GAsync", ("orderId", 9)),
        "api: a key that is no identifier" => Invoke("Sources.HAsync", ("value", "v")),
        "plain: the explicit name is a placeholder, the own name is not" => Invoke("PlainSources.AAsync", ("orderId", 7)),
        "plain: the own name is a placeholder, the explicit name is not" => Invoke("PlainSources.BAsync", ("id", 7)),
        "plain: a route value under an explicit name" => Invoke("PlainSources.CAsync", ("orderId", 7)),
        "plain: a query value under the name of a placeholder" => Invoke("PlainSources.DAsync", ("orderId", 7)),
        "plain: no attribute at all" => Invoke("PlainSources.EAsync", ("id", 9), ("size", 3)),
        _ => throw new InvalidOperationException($"No call for the case '{label}'."),
    };

    /// <summary>A filter with the two values that are never null, and the given members.</summary>
    private object Filter(params (string Name, object? Value)[] members)
        => New("ItemFilter", [("Page", 1), ("Order", "Ascending"), .. members]);

    /// <summary>
    /// Creates a generated record. Members are given by name, the later one winning; every other
    /// member is null or its type's default. An enum is given by its member name.
    /// </summary>
    private object New(string type, params (string Name, object? Value)[] members)
    {
        var constructor = _backend.Client.GetTypes().Single(t => t.Name == type).GetConstructors().Single();
        var arguments = constructor.GetParameters().Select(parameter =>
        {
            var given = members.Where(m => m.Name == parameter.Name).ToList();
            if (given.Count > 0)
                return Convert(given[^1].Value, parameter.ParameterType);
            return parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
        }).ToArray();
        return constructor.Invoke(arguments);
    }

    /// <summary>A test value as the generated type takes it: an enum by name, a typed array for a collection of generated types.</summary>
    private static object? Convert(object? value, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (value is string name && target.IsEnum)
            return Enum.Parse(target, name);

        var element = target.IsArray ? target.GetElementType() : target.IsGenericType && target.GetGenericArguments().Length == 1 ? target.GetGenericArguments()[0] : null;
        if (value is Array items && element is not null && value is not byte[])
        {
            var typed = Array.CreateInstance(element, items.Length);
            foreach (var (item, index) in items.Cast<object?>().Select((item, index) => (item, index)))
                typed.SetValue(Convert(item, element), index);
            return typed;
        }

        return value;
    }

    /// <summary>
    /// Calls a method of a generated client: of <c>QueryClient</c>, or of the client named before
    /// a dot (<c>Sources.AAsync</c>). Arguments are given by parameter name.
    /// </summary>
    private async Task<string[]> Invoke(string method, params (string Name, object? Value)[] arguments)
    {
        var resource = "Query";
        if (method.Split('.') is [var named, var rest])
            (resource, method) = (named, rest);
        var type = _backend.Client.GetTypes().Single(t => t.Name == resource + "Client");
        var client = Activator.CreateInstance(type, _backend.Http, null)!;
        var info = type.GetMethod(method) ?? throw new InvalidOperationException($"{method} was not generated.");

        var values = info.GetParameters().Select(parameter =>
        {
            if (parameter.ParameterType == typeof(CancellationToken))
                return CancellationToken.None;
            var byName = arguments.Where(a => a.Name == parameter.Name).ToList();
            return byName.Count == 1
                ? Convert(byName[0].Value, parameter.ParameterType)
                : throw new InvalidOperationException($"No argument for parameter '{parameter.Name}' of {method}.");
        }).ToArray();

        var task = (Task)info.Invoke(client, values)!;
        await task;
        return (string[]?)GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task)) ?? Never;
    }

    /// <summary>The backend in memory, the client generated for it, and the last request it got.</summary>
    public sealed class Backend : IAsyncLifetime
    {
        private WebApplication? _app;

        public HttpClient Http { get; private set; } = null!;

        /// <summary>The path and query of the last request, as the client wrote them.</summary>
        public string? LastUrl { get; private set; }

        public Assembly Client { get; } = GenerateClient();

        public async Task InitializeAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            Startup.Configure(builder.Services).ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(QueryController).Assembly));
            });

            _app = builder.Build();
            _app.MapControllers();
            await _app.StartAsync();
            Http = new HttpClient(new Recorder(this, _app.GetTestServer().CreateHandler())) { BaseAddress = new Uri("http://localhost/") };
        }

        public async Task DisposeAsync()
        {
            Http.Dispose();
            if (_app is not null)
                await _app.DisposeAsync();
        }

        private sealed class Recorder(Backend backend, HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                backend.LastUrl = request.RequestUri!.PathAndQuery;
                return base.SendAsync(request, cancellationToken);
            }
        }

        private static Assembly GenerateClient()
        {
            var files = Generate();
            return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
        }

        /// <summary>The .NET client for <c>QueryObjectEcho.cs</c>, which is embedded in this assembly.</summary>
        public static IReadOnlyList<EmittedFile> Generate()
        {
            // The usings an SDK project adds implicitly; the controller's file relies on them.
            const string ImplicitUsings = """
                global using System;
                global using System.Collections.Generic;
                global using System.Linq;
                global using System.Threading.Tasks;
                """;
            using var stream = typeof(Backend).Assembly.GetManifestResourceStream("QueryObjectEcho.cs")
                ?? throw new InvalidOperationException("The embedded resource QueryObjectEcho.cs is missing.");
            using var reader = new StreamReader(stream);

            var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
            var compilation = CSharpCompilation.Create(
                "QueryObjectEcho",
                [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
                SampleBackendCompilation.BuildSharedReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

            var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "QueryObjectEcho",
                Target = "dotnet",
                // These tests are about what the client sends: the operations keep the result their action declares.
                Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
            }).Model;
            return DotNetGenerator.Generate(model, new GeneratorOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                RootNamespace = "QueryObjectEcho.Client",
                EmitBanner = false,
            });
        }
    }
}
