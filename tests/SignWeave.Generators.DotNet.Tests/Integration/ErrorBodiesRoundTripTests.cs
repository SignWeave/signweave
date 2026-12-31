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
    private async Task<object?> Call(string method, object?[] arguments, string? user = null, string? roles = null, string? accept = null)
    {
        var http = _app!.GetTestClient();
        if (user is not null)
            http.DefaultRequestHeaders.Add("X-User", user);
        if (roles is not null)
            http.DefaultRequestHeaders.Add("X-Roles", roles);
        if (accept is not null)
            http.DefaultRequestHeaders.Add("Accept", accept);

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

    [Theory]
    [InlineData("label", null, "text/plain; charset=utf-8", "There is no order 0.")]
    [InlineData("label", "application/json", "application/json; charset=utf-8", "\"There is no order 0.\"")]
    [InlineData("note", null, "application/json; charset=utf-8", "\"There is no order 0.\"")]
    [InlineData("note", "text/plain", "application/json; charset=utf-8", "\"There is no order 0.\"")]
    public async Task A_String_Of_An_Error_Arm_Is_Text_Or_A_Json_String_As_The_Action_And_The_Request_Say(
        string action, string? accept, string contentType, string body)
    {
        // #261, the premise: ActionResult's BadRequest("…") is text unless the request accepts
        // JSON only, a typed BadRequest<string> is always JSON. HttpClient sends no Accept.
        using var http = _app!.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/error-bodies/orders/0/{action}");
        if (accept is not null)
            request.Headers.Add("Accept", accept);
        using var response = await http.SendAsync(request);

        Assert.Equal(400, (int)response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.ToString());
        Assert.Equal(body, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The value of a member of a case, e.g. the <c>ErrorInfo</c> of a case whose bodies the client tells apart.</summary>
    private static object? Member(object? result, string name) => result!.GetType().GetProperty(name)!.GetValue(result);

    private static string? CodeOf(object? error) => (string?)Member(error, "Code");

    [Theory]
    [InlineData("LabelAsync", null)]
    [InlineData("LabelAsync", "application/json")]
    [InlineData("NoteAsync", null)]
    public async Task An_Own_String_And_The_Global_Body_Arrive_In_One_Arm_Each_In_Its_Member(string method, string? accept)
    {
        // #261: the action's own text, whether the server wrote it as text or as a JSON string;
        // #269: each in the member of its form.
        var own = await Call(method, [0], accept: accept);
        Assert.Equal("BadRequest", Case(own));
        Assert.Equal("There is no order 0.", Member(own, "String"));
        Assert.Null(Member(own, "ErrorInfo"));

        // The middleware's ErrorInfo, in the same arm.
        var global = await Call(method, [-1], accept: accept);
        Assert.Equal("BadRequest", Case(global));
        Assert.Null(Member(global, "String"));
        Assert.Equal("invalid", CodeOf(Member(global, "ErrorInfo")));

        Assert.Equal("Ok", Case(await Call(method, [7], accept: accept)));
    }

    [Fact]
    public async Task An_Own_Problem_And_The_Global_Body_That_Cannot_Be_Told_Apart_Are_A_JsonElement()
    {
        // TypedResults writes the action's ProblemDetails as application/json: nothing tells it
        // from the ErrorInfo (SW2004).
        var own = await Call("CheckAsync", [0]);
        Assert.Equal("BadRequest", Case(own));
        Assert.Equal("There is no order 0.", ((System.Text.Json.JsonElement)Value(own)!).GetProperty("title").GetString());

        var global = await Call("CheckAsync", [-1]);
        Assert.Equal("BadRequest", Case(global));
        Assert.Equal("invalid", ((System.Text.Json.JsonElement)Value(global)!).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_Own_Empty_404_And_The_Middlewares_404_Share_The_Arm_With_The_Global_Body()
    {
        var own = await Call("FindAsync", [0]);
        Assert.Equal("NotFound", Case(own));
        Assert.Null(Value(own));

        var global = await Call("FindAsync", [-1]);
        Assert.Equal("NotFound", Case(global));
        Assert.Equal("missing", Code(global));
    }

    [Fact]
    public async Task The_ProblemDetails_Mvc_Writes_Into_An_Own_404_And_The_Middlewares_404_Are_Told_Apart()
    {
        // The content type application/problem+json says which (#269).
        var own = await Call("LocateAsync", [0]);
        Assert.Equal("NotFound", Case(own));
        Assert.Equal("Not Found", Member(Member(own, "ProblemDetails"), "Title"));
        Assert.Null(Member(own, "ErrorInfo"));

        var global = await Call("LocateAsync", [-1]);
        Assert.Equal("NotFound", Case(global));
        Assert.Equal("missing", CodeOf(Member(global, "ErrorInfo")));
        Assert.Null(Member(global, "ProblemDetails"));
    }

    [Theory]
    [InlineData("LabelAsync")]
    [InlineData("LocateAsync")]
    public async Task A_Body_That_Is_None_Of_The_Forms_Arrives_In_The_Unexpected_Case(string method)
    {
        // Every form has a test of its own (#269): a JSON object that passes none, as a proxy
        // might answer, is the catch-all case's, with its text and its JSON.
        var unexpected = await Call(method, [1]);
        Assert.Equal("Unexpected", Case(unexpected));
        Assert.Equal("{\"detail\":1}", Member(unexpected, "Body"));
        Assert.Equal(1, ((System.Text.Json.JsonElement?)Member(unexpected, "Json"))!.Value.GetProperty("detail").GetInt32());
    }

    [Fact]
    public async Task A_Status_Without_A_Body_Has_No_Member_Set()
    {
        var empty = await Call("NoteAsync", [-2]);
        Assert.Equal("BadRequest", Case(empty));
        Assert.Null(Member(empty, "String"));
        Assert.Null(Member(empty, "ErrorInfo"));
    }

    [Fact]
    public async Task An_Own_Rejection_And_The_Global_Body_Are_Told_Apart_Next_To_The_Validation_Problem()
    {
        var own = await Call("RenameAsync", [0, Order(1)]);
        Assert.Equal("taken", Member(Member(own, "Rejection"), "Reason"));
        var global = await Call("RenameAsync", [-1, Order(1)]);
        Assert.Equal("invalid", CodeOf(Member(global, "ErrorInfo")));
        Assert.Null(Member(global, "Rejection"));
        Assert.Null(Member(global, "ValidationProblemDetails"));
    }

    private static object Order(int id) => Activator.CreateInstance(Client.Value.GetType("ErrorBodiesBackend.Client.Contracts.Order", throwOnError: true)!, id)!;

    [Fact]
    public void The_Cases_Have_A_Member_Per_Form_Or_The_Type_Of_Their_Body()
    {
        static string Members(string result, string arm)
            => string.Join(", ", Client.Value.GetType($"ErrorBodiesBackend.Client.Rest.ErrorBodiesOrders{result}Result+{arm}", throwOnError: true)!
                // The arm's own members: Status, Headers and the like are on every result (#405).
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(p => p.Name != "EqualityContract").Select(p => $"{p.Name}: {p.PropertyType.Name}"));

        Assert.Equal("String: String, ErrorInfo: ErrorInfo", Members("Label", "BadRequest"));
        Assert.Equal("String: String, ErrorInfo: ErrorInfo", Members("Note", "BadRequest"));
        Assert.Equal("ProblemDetails: ProblemDetails, ErrorInfo: ErrorInfo", Members("Locate", "NotFound"));
        Assert.Equal("ValidationProblemDetails: ValidationProblemDetails, Rejection: Rejection, ErrorInfo: ErrorInfo", Members("Rename", "BadRequest"));
        // Forms that cannot be told apart are a JsonElement (ADR 0017); one body is its type.
        Assert.Equal("Value: Nullable`1", Members("Check", "BadRequest"));
        Assert.Equal("Value: ErrorInfo", Members("Find", "NotFound"));
        Assert.Equal("Value: ErrorInfo", Members("Lookup", "NotFound"));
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
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "ErrorBodiesBackend",
            Target = "dotnet",
        });
        Assert.DoesNotContain(extraction.Diagnostics, d => d.Code == "SW2009");
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "ErrorBodiesBackend.Client",
            EmitBanner = false,
        });
        return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs"));
    }
}
