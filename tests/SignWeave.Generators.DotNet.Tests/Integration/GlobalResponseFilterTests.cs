using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #194, the premise of ADR 0032: a response type added to MVC's global filters is what ASP.NET
/// Core's own ApiExplorer reports for every action, so it is the framework's way to declare a
/// response once for the whole API. The first tests ask a real ApiExplorer, without SignWeave.
/// The others read the very same source with SignWeave and call the client generated from it.
/// </summary>
public sealed class GlobalResponseFilterTests
{
    // ── What the framework reports ──

    private static readonly Lazy<IReadOnlyDictionary<string, string[]>> Explored = new(Explore);

    /// <summary>The responses ApiExplorer reports per action of the backend, as <c>status:Type</c>.</summary>
    private static IReadOnlyDictionary<string, string[]> Explore()
    {
        var builder = WebApplication.CreateBuilder();
        GlobalResponsesBackend.Startup.Configure(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(GlobalResponsesBackend.Startup).Assembly));
        });
        var app = builder.Build();
        try
        {
            return app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
                .SelectMany(group => group.Items)
                .Where(d => d.ActionDescriptor is ControllerActionDescriptor { ControllerName: "GlobalOrders" })
                .ToDictionary(
                    d => ((ControllerActionDescriptor)d.ActionDescriptor).ActionName,
                    d => d.SupportedResponseTypes.OrderBy(r => r.StatusCode).Select(r => $"{r.StatusCode}:{r.Type?.Name}").ToArray());
        }
        finally
        {
            ((IDisposable)app).Dispose();
        }
    }

    [Fact]
    public void ApiExplorer_Reports_A_Global_Response_Type_Filter_For_Every_Action()
    {
        Assert.Equal(5, Explored.Value.Count);
        Assert.All(Explored.Value.Values, responses =>
        {
            Assert.Contains("401:ErrorInfo", responses);
            Assert.Contains("403:ErrorInfo", responses);
            Assert.Contains("500:ErrorInfo", responses);
        });
        // An action that declares nothing itself gets the 400 as well.
        Assert.Contains("400:ErrorInfo", Explored.Value["Get"]);
    }

    [Fact]
    public void ApiExplorer_Lets_An_Annotation_On_The_Action_Win_For_Its_Status()
    {
        Assert.Contains("400:OwnError", Explored.Value["Create"]);
        Assert.DoesNotContain("400:ErrorInfo", Explored.Value["Create"]);
    }

    [Fact]
    public void ApiExplorer_Lets_The_Global_Filter_Replace_A_Status_Of_The_Return_Type()
    {
        // Results<Ok<Order>, BadRequest<OwnError>>: the filter is an annotation to ApiExplorer, and
        // an annotation replaces the return type's arm (ADR 0019). SignWeave does not follow it
        // here: the action's own, compiler-checked declaration is the more specific one (ADR 0032).
        Assert.Contains("400:ErrorInfo", Explored.Value["Replace"]);
        Assert.DoesNotContain("400:OwnError", Explored.Value["Replace"]);
    }

    [Fact]
    public void ApiExplorer_Reports_401_And_403_For_An_Anonymous_Action_As_Well()
    {
        // The framework does not connect a response type with authorization. SignWeave does
        // (ADR 0032): a global 401 or 403 only types an arm that authorization derives.
        Assert.Contains("401:ErrorInfo", Explored.Value["Get"]);
        Assert.Contains("403:ErrorInfo", Explored.Value["Get"]);
    }

    [Fact]
    public void ApiExplorer_Drops_The_Success_Response_Of_ActionResult_T_Once_A_Global_Filter_Exists()
    {
        // ActionResult<Order> is reported as 200 only while no annotation exists at all. With the
        // global filter the action "has annotations", and none of them names a success status.
        // An OpenAPI document of this backend therefore loses its 200; SignWeave keeps the arm.
        Assert.DoesNotContain(Explored.Value["Get"], r => r.StartsWith('2'));
        Assert.DoesNotContain(Explored.Value["Mine"], r => r.StartsWith('2'));
        // A return type with endpoint metadata keeps its success response.
        Assert.Contains("200:Order", Explored.Value["Replace"]);
        Assert.Contains("204:Void", Explored.Value["Delete"]);
    }

    // ── What SignWeave makes of the same source ──

    private static readonly Lazy<Model> Extracted = new(() =>
    {
        // The usings an SDK project adds implicitly; the backend's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(GlobalResponseFilterTests).Assembly.GetManifestResourceStream("GlobalResponsesBackend.cs")
            ?? throw new InvalidOperationException("The embedded resource GlobalResponsesBackend.cs is missing.");
        using var reader = new StreamReader(stream);
        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "GlobalResponsesBackend",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "GlobalResponsesBackend",
            Target = "dotnet",
        }).Model;
    });

    private static string[] Arms(string operation)
        => Extracted.Value.Rest.Single().Operations.Single(o => o.Name == operation).Responses
            .Select(r => r.BodyTypes.Count == 0
                ? $"{r.StatusCode}"
                : $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(t => t is NamedTypeRef named ? named.Target.Value.Split('.')[^1] : t is ArrayTypeRef ? "[]" : "?"))}")
            .ToArray();

    [Fact]
    public void SignWeave_Gives_Every_Operation_The_Global_Arms_And_Types_Only_Derived_401_And_403()
    {
        Assert.Equal(["200:Order", "400:ErrorInfo", "500:ErrorInfo"], Arms("Get"));
        // The action's own 400 joins the global one (#261), where ApiExplorer reports one of the
        // two; with a body to validate it shares the status with the automatic 400 of
        // [ApiController] as well (ADR 0035).
        Assert.Equal(["200:Order", "400:OwnError|ErrorInfo|ValidationProblemDetails", "500:ErrorInfo"], Arms("Create"));
        Assert.Equal(["200:Order", "400:OwnError|ErrorInfo|ValidationProblemDetails", "500:ErrorInfo"], Arms("Replace"));
        Assert.Equal(["204", "400:ErrorInfo", "401:ErrorInfo", "403:ErrorInfo", "500:ErrorInfo"], Arms("Delete"));
        Assert.Equal(["200:[]", "400:ErrorInfo", "401:ErrorInfo", "500:ErrorInfo"], Arms("Mine"));
    }

    private static readonly Lazy<Assembly> Client = new(() =>
    {
        var files = DotNetGenerator.Generate(Extracted.Value, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "GlobalResponsesBackend.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
    });

    private sealed class Stub(HttpStatusCode status, string contentType, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) });
    }

    private static async Task<object> Call(string method, object?[] arguments, HttpStatusCode status, string body)
    {
        var clientType = Client.Value.GetType("GlobalResponsesBackend.Client.Rest.GlobalOrdersClient", throwOnError: true)!;
        var http = new HttpClient(new Stub(status, "application/json", body)) { BaseAddress = new Uri("http://localhost/") };
        var client = Activator.CreateInstance(clientType, http, null)!;
        var task = (Task)clientType.GetMethod(method)!.Invoke(client, [.. arguments, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "BadRequest")]
    [InlineData(HttpStatusCode.InternalServerError, "InternalServerError")]
    public async Task The_Client_Of_An_Operation_That_Declares_Nothing_Reads_The_Global_Body(HttpStatusCode status, string expectedCase)
    {
        // Get returned a bare Order before; with a global arm it returns a result (ADR 0032).
        var result = await Call("GetAsync", [1], status, """{"code":"E17","message":"No."}""");

        Assert.Equal(expectedCase, result.GetType().Name);
        var error = result.GetType().GetProperty("Value")!.GetValue(result)!;
        Assert.Equal("ErrorInfo", error.GetType().Name);
        Assert.Equal("E17", error.GetType().GetProperty("Code")!.GetValue(error));
    }

    [Fact]
    public async Task The_Client_Reads_The_Body_Of_A_Derived_403()
    {
        var result = await Call("DeleteAsync", [1], HttpStatusCode.Forbidden, """{"code":"forbidden","message":"No."}""");

        Assert.Equal("Forbidden", result.GetType().Name);
        var error = result.GetType().GetProperty("Value")!.GetValue(result)!;
        Assert.Equal("forbidden", error.GetType().GetProperty("Code")!.GetValue(error));
    }

    [Fact]
    public async Task A_401_Of_An_Anonymous_Operation_Is_Not_Declared()
    {
        var result = await Call("GetAsync", [1], HttpStatusCode.Unauthorized, """{"code":"x","message":"y"}""");

        Assert.Equal("Unexpected", result.GetType().Name);
    }
}
