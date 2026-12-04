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
/// #163, ADR 0029: behind a route constraint the generated .NET client writes an enum in the
/// form that passes it, the member's number or its name, and by its name where the constraint
/// does not decide. The backend is <c>IntegerEnumEcho.ColoursController</c>, hosted in memory;
/// the client is generated from its source file.
/// </summary>
public sealed class EnumRouteConstraintRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<Assembly> Client = new(GenerateClient);

    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private string? _lastUrl;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(IntegerEnumEcho.ColoursController).Assembly));
        });
        _app = builder.Build();
        _app.MapControllers();
        await _app.StartAsync();
        _http = new HttpClient(new Recorder(this, _app.GetTestServer().CreateHandler())) { BaseAddress = new Uri("http://localhost/") };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    [Theory]
    // No constraint, or one both forms pass: the name.
    [InlineData("PlainAsync", "/colours/plain/Green")]
    // Only the numbers pass.
    [InlineData("NumberAsync", "/colours/number/1")]
    [InlineData("ShortAsync", "/colours/short/1")]
    [InlineData("DigitsAsync", "/colours/digits/1")]
    // Only the names pass.
    [InlineData("AlphaAsync", "/colours/alpha/Green")]
    [InlineData("LongAsync", "/colours/long/Green")]
    [InlineData("CapsAsync", "/colours/caps/Green")]
    public async Task An_Enum_Is_Written_In_The_Form_That_Passes_The_Constraint(string method, string url)
    {
        var type = Client.Value.GetTypes().Single(t => t.Name == "ColoursClient");
        var green = Enum.Parse(Client.Value.GetTypes().Single(t => t.Name == "Colour"), "Green");

        var task = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, _http, null), [green, CancellationToken.None])!;
        await task;

        Assert.Equal(url, _lastUrl);
        Assert.Equal(["Green"], (string[])GeneratedResults.OfOneArm(GeneratedResults.ResultOf(task))!);
    }

    private sealed class Recorder(EnumRouteConstraintRoundTripTests test, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            test._lastUrl = request.RequestUri!.PathAndQuery;
            return base.SendAsync(request, cancellationToken);
        }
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
        using var stream = typeof(EnumRouteConstraintRoundTripTests).Assembly.GetManifestResourceStream("IntegerEnumEcho.cs")
            ?? throw new InvalidOperationException("The embedded resource IntegerEnumEcho.cs is missing.");
        using var reader = new StreamReader(stream);

        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "IntegerEnumEcho",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "IntegerEnumEcho",
            Target = "dotnet",
        }).Model;
        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "IntegerEnumEcho.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
    }
}
