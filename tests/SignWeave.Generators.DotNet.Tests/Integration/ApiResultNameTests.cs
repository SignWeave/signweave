using System.Net;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #297: the names the results bring along. A type of the backend may have the name of an arm
/// (<c>Ok</c>, <c>Unexpected</c> …) or of a type of the client (<c>ApiResult</c>,
/// <c>ApiResultExtensions</c> …); the client compiles, and a body is the backend's type, not the
/// arm. Also: two clients in one file, and the test of every 2xx next to a declared 2xx.
/// </summary>
public sealed class ApiResultNameTests
{
    /// <summary>A backend whose one type has the given name, as the body of every arm.</summary>
    private static string Backend(string name) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record {{name}}(string Text);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/named")]
        public class NamedController : ControllerBase
        {
            // Ok and Unexpected.
            [HttpGet("one")]
            public ActionResult<{{name}}> One() => new {{name}}("one");

            // Created, BadRequest, NotFound and Unexpected, each with the type as its body.
            [HttpGet("arms/{id:int}"), ProducesResponseType<{{name}}>(201), ProducesResponseType<{{name}}>(400), ProducesResponseType<{{name}}>(404)]
            public IActionResult Arms(int id) => StatusCode(id switch { 1 => 201, 2 => 400, 3 => 404, _ => 418 }, new {{name}}("arm-" + id));

            // NoContent, and Conflict with the type as its body.
            [HttpDelete("{id:int}"), ProducesResponseType(204), ProducesResponseType<{{name}}>(409)]
            public IActionResult Remove(int id) => id == 1 ? StatusCode(204) : StatusCode(409, new {{name}}("taken"));
        }
        """;

    public static TheoryData<string> Names() =>
        ["Ok", "Created", "NoContent", "BadRequest", "NotFound", "Conflict", "Unexpected", "ApiResult", "ApiException", "ApiResultExtensions"];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_Type_Of_The_Backend_Named_Like_An_Arm_Or_A_Client_Type_Compiles(string name)
    {
        // Generate compiles the client, and throws where it does not.
        var client = InlineDotNetClient.Generate(Backend(name));

        // EnsureSuccess() returns the backend's type, written with its namespace.
        Assert.Equal(name, client.Success("NamedOneResult"));
        Assert.Equal(name, client.Success("NamedArmsResult"));
        Assert.Contains($"public global::Backend.Client.Contracts.{name} EnsureSuccess()", client.Result("NamedOneResult"));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Every_Arm_Carries_The_Type_Of_The_Backend_And_Not_The_Arm(string name)
    {
        var client = InlineDotNetClient.Generate(Backend(name));
        await using var backend = await InlineBackend.HostAsync(Backend(name));
        var contract = $"Backend.Client.Contracts.{name}";

        var one = await ResultAsync(client, backend, "OneAsync");
        Assert.Equal("Ok", one.GetType().Name);
        Assert.Equal(contract, Value(one).GetType().FullName);
        Assert.Equal("one", Get<string>(Value(one), "Text"));

        foreach (var (id, arm) in new[] { (1, "Created"), (2, "BadRequest"), (3, "NotFound") })
        {
            var result = await ResultAsync(client, backend, "ArmsAsync", id);
            Assert.Equal(arm, result.GetType().Name);
            Assert.Equal(contract, Value(result).GetType().FullName);
            Assert.Equal("arm-" + id, Get<string>(Value(result), "Text"));
        }

        // A status nobody declares is the result's own Unexpected arm, also next to a type named Unexpected.
        var unexpected = await ResultAsync(client, backend, "ArmsAsync", 4);
        Assert.Equal("NamedArmsResult", unexpected.GetType().DeclaringType!.Name);
        Assert.Equal("Unexpected", unexpected.GetType().Name);
        Assert.Equal(418, Get<int>(unexpected, "Status"));

        var conflict = await ResultAsync(client, backend, "RemoveAsync", 2);
        Assert.Equal("Conflict", conflict.GetType().Name);
        Assert.Equal(contract, Value(conflict).GetType().FullName);

        // EnsureSuccess() on the task, from the root namespace.
        var extensions = client.Type("ApiResultExtensions", "Backend.Client");
        var onTask = extensions.GetMethods().Single(m => m.Name == "EnsureSuccess" && m.GetParameters()[0].ParameterType == client.Type("NamedClient").GetMethod("OneAsync")!.ReturnType);
        var success = (Task)onTask.Invoke(null, [Start(client, backend, "OneAsync", [])])!;
        await success;
        Assert.Equal(contract, GeneratedResults.ResultOf(success)!.GetType().FullName);
    }

    [Fact]
    public void With_Two_Clients_In_One_File_The_Bare_ApiException_Is_Ambiguous()
    {
        // Each client has its own ApiException in its root namespace (#297, decided by the owner).
        // A file that imports both root namespaces cannot use the bare name: CS0104.
        var problem = Assert.Single(TwoClientsWith("""
            using Alpha.Client;
            using Beta.Client;

            namespace Consumer;

            public static class Calls
            {
                public static int StatusOf(ApiException e) => e.Status;
            }
            """));

        Assert.Contains("Consumer.cs", problem);
        Assert.Contains("CS0104", problem);
        // The message is in the language of the machine; the names are not.
        Assert.Contains("Alpha.Client.ApiException", problem);
        Assert.Contains("Beta.Client.ApiException", problem);
    }

    [Fact]
    public void With_Two_Clients_In_One_File_An_Alias_A_Full_Name_Or_HttpRequestException_Compiles()
    {
        // What the documentation says to write instead.
        Assert.Empty(TwoClientsWith("""
            using System.Net.Http;
            using Alpha.Client;
            using Beta.Client;
            using AlphaError = Alpha.Client.ApiException;

            namespace Consumer;

            public static class Calls
            {
                public static int ByAlias(AlphaError e) => e.Status;

                public static int ByFullName(Beta.Client.ApiException e) => e.Status;

                public static async System.Threading.Tasks.Task<int> CatchBothAsync(System.Func<System.Threading.Tasks.Task> call)
                {
                    try
                    {
                        await call();
                        return 0;
                    }
                    catch (HttpRequestException e)
                    {
                        return e is AlphaError a ? a.Status : e is Beta.Client.ApiException b ? b.Status : -1;
                    }
                }
            }
            """));
    }

    /// <summary>The problems of a consumer file compiled together with two clients of the same backend, in the root namespaces Alpha.Client and Beta.Client.</summary>
    private static IReadOnlyList<string> TwoClientsWith(string consumerSource)
    {
        const string Source = """
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            public sealed record Item(int Id);

            [ApiController, Route("api/items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet("{id:int}")] public ActionResult<Item> Get(int id) => new Item(id);
            }
            """;
        var alpha = InlineDotNetClient.Generate(Source, rootNamespace: "Alpha.Client");
        var beta = InlineDotNetClient.Generate(Source, rootNamespace: "Beta.Client");
        return GeneratedCodeCompiler.Problems(
            alpha.RestFiles().Select(f => new EmittedFile("Alpha/" + f.RelativePath, f.Contents))
                // The global usings of one client serve both; twice, their aliases clash (CS1537).
                .Concat(beta.RestFiles().Where(f => f.RelativePath != "Internal/GlobalUsings.cs").Select(f => new EmittedFile("Beta/" + f.RelativePath, f.Contents)))
                .Append(new EmittedFile("Consumer.cs", consumerSource)));
    }

    [Theory]
    // A declared 2xx is its own arm, also where the operation takes every other 2xx (ADR 0040, 7).
    [InlineData(201, "Created")]
    [InlineData(200, "Ok")]
    [InlineData(202, "Ok")]
    public async Task A_Declared_2xx_Wins_Over_The_Arm_Of_Every_2xx(int status, string arm)
    {
        // A backend cannot declare this today: a declared 2xx removes the arm of every 2xx
        // (#197), and a global arm is 4xx or 5xx (ADR 0032). The IR can, so the client is
        // generated from it and called with an answer of the test's own.
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            Rest =
            [
                new RestResource
                {
                    Name = "Items",
                    RoutePrefix = "items",
                    Operations =
                    [
                        new RestOperation
                        {
                            Name = "Touch",
                            Method = RestMethod.Post,
                            Path = "touch",
                            Parameters = [],
                            // The arm of every 2xx first, so its test comes first.
                            Responses = [new RestResponse { StatusCode = 200, TakesAnySuccessStatus = true }, new RestResponse { StatusCode = 201 }],
                            Filter = FilterMetadata.Empty,
                        },
                    ],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = true },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = true },
            },
        };
        var files = DotNetGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "Test.Client", EmitBanner = false });
        var assembly = GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "FileResponse.cs" or "ApiResult.cs" or "Rest/RestClients.cs" || f.RelativePath.StartsWith("Internal/", StringComparison.Ordinal)));
        var type = assembly.GetTypes().Single(t => t.IsClass && t.Name == "ItemsClient");
        using var http = new HttpClient(new Answer((HttpStatusCode)status)) { BaseAddress = new Uri("http://localhost/") };

        var task = (Task)type.GetMethod("TouchAsync")!.Invoke(Activator.CreateInstance(type, http, null), [CancellationToken.None])!;
        await task;

        Assert.Equal(arm, GeneratedResults.ResultOf(task)!.GetType().Name);
    }

    /// <summary>Answers every request with a status and no body.</summary>
    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent([]) });
    }

    private static Task Start(InlineDotNetClient client, InlineBackend backend, string method, object?[] arguments)
    {
        var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var type = client.Type("NamedClient");
        return (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
    }

    private static async Task<object> ResultAsync(InlineDotNetClient client, InlineBackend backend, string method, params object?[] arguments)
    {
        var task = Start(client, backend, method, arguments);
        await task;
        return GeneratedResults.ResultOf(task)!;
    }

    private static object Value(object arm) => Get<object>(arm, "Value");

    private static T Get<T>(object target, string property) => (T)target.GetType().GetProperty(property)!.GetValue(target)!;
}
