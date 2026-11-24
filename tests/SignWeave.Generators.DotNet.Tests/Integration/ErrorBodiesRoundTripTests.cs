using System.Reflection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using TestAuthentication;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #194, ADR 0032, end to end: a hosted backend writes its errors in an exception middleware and
/// an authorization result handler, declares their body once with global response type filters,
/// and the generated .NET client, called against that backend, hands every one of them over as
/// the typed arm of its status. Nothing is stubbed: the bodies are the ones the backend writes.
/// </summary>
public sealed class ErrorBodiesRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<Assembly> Client = new(GenerateClient);

    private WebApplication? _app;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        ErrorBodiesBackend.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(ErrorBodiesBackend.Startup).Assembly));
        });
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);

        _app = builder.Build();
        ErrorBodiesBackend.Startup.UseBackend(_app);
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    /// <summary>Calls a method of the generated client against the hosted backend and returns its result.</summary>
    private async Task<object?> Call(string method, object?[] arguments, string? user = null, string? roles = null)
    {
        var http = _app!.GetTestClient();
        if (user is not null)
            http.DefaultRequestHeaders.Add("X-User", user);
        if (roles is not null)
            http.DefaultRequestHeaders.Add("X-Roles", roles);

        var clientType = Client.Value.GetType("ErrorBodiesBackend.Client.Rest.ErrorBodiesOrdersClient", throwOnError: true)!;
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod(method)!.Invoke(client, [.. arguments, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }

    private static string Case(object? result) => result!.GetType().Name;

    private static object? Value(object? result) => result!.GetType().GetProperty("Value")!.GetValue(result);

    private static string? Code(object? result) => Value(result) is { } error ? (string?)error.GetType().GetProperty("Code")!.GetValue(error) : null;

    [Fact]
    public async Task An_Exception_The_Middleware_Turns_Into_An_Error_Arrives_In_The_Global_Arm_Of_Its_Status()
    {
        // The action declares neither status; the backend declares both once.
        var badRequest = await Call("GetAsync", [-1]);
        Assert.Equal("BadRequest", Case(badRequest));
        Assert.Equal("invalid", Code(badRequest));

        var serverError = await Call("GetAsync", [0]);
        Assert.Equal("InternalServerError", Case(serverError));
        Assert.Equal("failed", Code(serverError));
    }

    [Fact]
    public async Task A_Success_Arrives_In_The_Success_Arm()
    {
        var ok = await Call("GetAsync", [7]);

        Assert.Equal("Ok", Case(ok));
        Assert.Equal(7, Value(ok)!.GetType().GetProperty("Id")!.GetValue(Value(ok)));
    }

    [Fact]
    public async Task An_Action_Without_A_Result_Succeeds_In_Its_200_Arm()
    {
        // #213: typed 204, the 200 the server answers was the catch-all arm of every such call.
        Assert.Equal("Ok", Case(await Call("TouchAsync", [])));
    }

    [Fact]
    public async Task An_Anonymous_Operation_Succeeds_Without_A_Caller()
    {
        Assert.Equal("Ok", Case(await Call("OpenAsync", [])));
    }

    [Fact]
    public async Task The_401_Of_The_Result_Handler_Arrives_In_The_Derived_Arm_With_Its_Body()
    {
        var unauthorized = await Call("MineAsync", []);
        Assert.Equal("Unauthorized", Case(unauthorized));
        Assert.Equal("unauthenticated", Code(unauthorized));

        Assert.Equal("Ok", Case(await Call("MineAsync", [], user: "ann")));
    }

    [Fact]
    public async Task The_403_Of_The_Result_Handler_Arrives_In_The_Derived_Arm_With_Its_Body()
    {
        var forbidden = await Call("DeleteAsync", [1], user: "ann");
        Assert.Equal("Forbidden", Case(forbidden));
        Assert.Equal("forbidden", Code(forbidden));

        Assert.Equal("NoContent", Case(await Call("DeleteAsync", [1], user: "ann", roles: "admin")));
    }

    [Fact]
    public async Task A_401_The_Action_Answers_Itself_And_The_Middlewares_401_Share_One_Arm()
    {
        // The middleware's has the global body, the action's own (UnauthorizedHttpResult) none.
        var fromMiddleware = await Call("SessionAsync", [false]);
        Assert.Equal("Unauthorized", Case(fromMiddleware));
        Assert.Equal("unauthenticated", Code(fromMiddleware));

        var fromAction = await Call("SessionAsync", [true], user: "ann");
        Assert.Equal("Unauthorized", Case(fromAction));
        Assert.Null(Value(fromAction));

        Assert.Equal("Ok", Case(await Call("SessionAsync", [false], user: "ann")));
    }

    private static Assembly GenerateClient()
    {
        // The usings an SDK project adds implicitly; the backend's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(ErrorBodiesRoundTripTests).Assembly.GetManifestResourceStream("ErrorBodiesBackend.cs")
            ?? throw new InvalidOperationException("The embedded resource ErrorBodiesBackend.cs is missing.");
        using var reader = new StreamReader(stream);
        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "ErrorBodiesBackend",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "ErrorBodiesBackend",
            Target = "dotnet",
        });
        Assert.DoesNotContain(extraction.Diagnostics, d => d.Code == "SW2009");
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "ErrorBodiesBackend.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "Internal/GlobalUsings.cs"));
    }
}
