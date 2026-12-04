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
/// #53, ADR 0032, end to end: a hosted backend with a fallback policy and status code pages that
/// write ProblemDetails, none of which an action declares. The generated .NET client, called
/// against that backend, has an arm for every answer: the 401 of an action without
/// <c>[Authorize]</c>, and the ProblemDetails the pages write into an empty error.
/// </summary>
public sealed class AppWideResponsesRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<Assembly> Client = new(GenerateClient);

    private WebApplication? _app;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        AppWideResponsesBackend.Startup.AddBackend(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(AppWideResponsesBackend.Startup).Assembly));
        });
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);

        _app = builder.Build();
        AppWideResponsesBackend.Startup.UseBackend(_app);
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    private async Task<object?> Call(string method, object?[] arguments, string? user = null)
    {
        var http = _app!.GetTestClient();
        if (user is not null)
            http.DefaultRequestHeaders.Add("X-User", user);

        var clientType = Client.Value.GetType("AppWideResponsesBackend.Client.Rest.AppWideClient", throwOnError: true)!;
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod(method)!.Invoke(client, [.. arguments, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")?.GetValue(task);
    }

    private static string Case(object? result) => result!.GetType().Name;

    /// <summary>The <c>status</c> member of the ProblemDetails an error case carries, or null without one.</summary>
    private static int? ProblemStatus(object? result)
        => result!.GetType().GetProperty("Value")!.GetValue(result) is { } problem
            ? (int?)problem.GetType().GetProperty("Status")!.GetValue(problem)
            : null;

    [Fact]
    public async Task An_Action_Without_Authorize_Answers_401_Under_The_Fallback_Policy_In_Its_Derived_Arm()
    {
        var unauthorized = await Call("PlainAsync", []);
        Assert.Equal("Unauthorized", Case(unauthorized));
        // The status code pages filled the middleware's empty 401.
        Assert.Equal(401, ProblemStatus(unauthorized));

        Assert.Equal("Ok", Case(await Call("PlainAsync", [], user: "ann")));
    }

    [Fact]
    public async Task An_Empty_404_Of_An_Action_Carries_The_ProblemDetails_The_Pages_Wrote()
    {
        var notFound = await Call("GetAsync", [0], user: "ann");
        Assert.Equal("NotFound", Case(notFound));
        Assert.Equal(404, ProblemStatus(notFound));

        Assert.Equal("Ok", Case(await Call("GetAsync", [5], user: "ann")));
    }

    [Fact]
    public async Task A_403_Of_The_Middleware_Carries_The_ProblemDetails_Too()
    {
        var forbidden = await Call("AdminAsync", [], user: "ann");

        Assert.Equal("Forbidden", Case(forbidden));
        Assert.Equal(403, ProblemStatus(forbidden));
    }

    [Fact]
    public async Task An_Anonymous_Operation_Is_Not_Under_The_Fallback_Policy_And_Returns_Its_Value()
    {
        // One arm: its value is what EnsureSuccess() returns (#297).
        var order = GeneratedResults.OfOneArm(await Call("OpenAsync", []));

        Assert.Equal(1, order!.GetType().GetProperty("Id")!.GetValue(order));
    }

    [Fact]
    public async Task An_Action_Without_A_Result_Succeeds_In_Its_200_Arm_And_Is_Guarded_Too()
    {
        Assert.Equal("Ok", Case(await Call("TouchAsync", [], user: "ann")));
        Assert.Equal("Unauthorized", Case(await Call("TouchAsync", [])));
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
        using var stream = typeof(AppWideResponsesRoundTripTests).Assembly.GetManifestResourceStream("AppWideResponsesBackend.cs")
            ?? throw new InvalidOperationException("The embedded resource AppWideResponsesBackend.cs is missing.");
        using var reader = new StreamReader(stream);
        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "AppWideResponsesBackend",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "AppWideResponsesBackend",
            Target = "dotnet",
        });
        Assert.DoesNotContain(extraction.Diagnostics, d => d.Code == "SW2009");
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "AppWideResponsesBackend.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
    }
}
