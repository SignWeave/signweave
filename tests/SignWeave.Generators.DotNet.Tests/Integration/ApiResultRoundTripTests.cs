using System.Net;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #297, ADR 0040 (addendum): every REST method returns its result, and <c>EnsureSuccess()</c>
/// gives the success body or throws an <c>ApiException</c>. Measured against a hosted backend:
/// what the exception carries for a declared error and for a status nobody declares, that it is
/// an <see cref="HttpRequestException"/>, the extension on the task, an action that says nothing
/// about its success, a file in an arm that is thrown, and cancellation.
/// </summary>
public sealed class ApiResultRoundTripTests
{
    private const string Backend = """
        using System.IO;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Item(int Id, string Name);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/items")]
        public class ItemsController : ControllerBase
        {
            private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x00, 0xFF, 0x0A];

            // 200 and 404 declared; 202 and 503 nobody declares.
            [HttpGet("{id:int}"), ProducesResponseType(404)]
            public ActionResult<Item> Get(int id)
            {
                Response.Headers["X-Trace"] = "trace-" + id;
                return id switch
                {
                    1 => new Item(1, "one"),
                    2 => StatusCode(202, new Item(2, "two")),
                    3 => StatusCode(503, "down"),
                    _ => NotFound(),
                };
            }

            // Says nothing about its success (SW2006): every 2xx is its success.
            [HttpPost("touch/{code:int}")]
            public IActionResult Touch(int code) => StatusCode(code);

            // An error status whose body nobody declares, answered with a file.
            [HttpGet("paper/{id:int}"), ProducesResponseType<Item>(200), ProducesResponseType(typeof(object), 409)]
            public IActionResult Paper(int id) => id == 1 ? Ok(new Item(1, "one")) : new ConflictObjectResult(new MemoryStream(Pdf)) { ContentTypes = { "application/pdf" } };

            [HttpGet("report")]
            public FileContentResult Report() => File(Pdf, "application/pdf", "report.pdf");

            // Two success arms with the same body (option F): 200 and 201 with an Item, and a 404.
            [HttpPut("{id:int}"), ProducesResponseType<Item>(200), ProducesResponseType<Item>(201), ProducesResponseType(404)]
            public IActionResult Put(int id) => id switch { 1 => Ok(new Item(1, "one")), 2 => StatusCode(201, new Item(2, "two")), _ => NotFound() };
        }

        // Without [ApiController], a declared error has no body: the arm carries none.
        [Route("api/plain")]
        public class PlainController : ControllerBase
        {
            [HttpGet("{id:int}"), ProducesResponseType<Item>(200), ProducesResponseType(409)]
            public IActionResult Get(int id) => id == 1 ? Ok(new Item(1, "one")) : Conflict("taken");
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    /// <summary>The client as its modern targets (net8.0, net10.0) build it.</summary>
    private static readonly Lazy<InlineDotNetClient> ModernClient = new(() => InlineDotNetClient.Generate(
        Backend, symbols: ["NET", "NETCOREAPP", "NET5_0_OR_GREATER", "NET6_0_OR_GREATER", "NET7_0_OR_GREATER", "NET8_0_OR_GREATER"]));

    /// <summary>Calls a method of ItemsClient, or of another client, and returns the task, not awaited.</summary>
    private static Task Start(InlineDotNetClient client, InlineBackend backend, string method, object?[] arguments, CancellationToken ct = default, HttpMessageHandler? handler = null, string clientName = "ItemsClient")
    {
        var http = new HttpClient(handler ?? backend.CreateHandler()) { BaseAddress = new Uri(backend.BaseUrl ?? "http://localhost/") };
        var type = client.Type(clientName);
        return (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, ct])!;
    }

    /// <summary>The result a method returns.</summary>
    private static async Task<object> ResultAsync(InlineDotNetClient client, InlineBackend backend, string method, params object?[] arguments)
    {
        var task = Start(client, backend, method, arguments);
        await task;
        return GeneratedResults.ResultOf(task)!;
    }

    /// <summary>Calls <c>EnsureSuccess()</c> of a result, and throws what it throws.</summary>
    private static object? EnsureSuccess(object result)
    {
        try
        {
            return result.GetType().GetMethod("EnsureSuccess", Type.EmptyTypes)!.Invoke(result, null);
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    private static T Get<T>(object target, string property) => (T)target.GetType().GetProperty(property)!.GetValue(target)!;

    [Fact]
    public async Task A_Declared_Error_Is_Its_Arm_And_EnsureSuccess_Throws_It_With_Status_Body_And_Headers()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "GetAsync", 4);

        // The method itself does not throw: it returns the arm.
        Assert.Equal("NotFound", result.GetType().Name);
        Assert.Equal(404, Get<object>(Get<object>(result, "Value"), "Status"));
        // EnsureSuccess() throws the ApiException, which an existing catch (HttpRequestException) still matches.
        HttpRequestException? caught = null;
        try
        {
            EnsureSuccess(result);
        }
        catch (HttpRequestException e)
        {
            caught = e;
        }
        Assert.NotNull(caught);
        Assert.Equal("ApiException", caught.GetType().Name);
        Assert.Equal(404, Get<int>(caught, "Status"));
        Assert.Contains("\"status\":404", Get<string>(caught, "Body"));
        Assert.Same(result, Get<object>(caught, "Result"));
        Assert.Contains("404", caught.Message);
        // The headers of the response and of its content, by name in any case.
        var headers = Get<IReadOnlyDictionary<string, IReadOnlyList<string>>>(caught, "Headers");
        Assert.Equal(["trace-4"], headers["x-trace"]);
        Assert.StartsWith("application/problem+json", Assert.Single(headers["Content-Type"]));
    }

    [Theory]
    // Several success arms with the same body: EnsureSuccess() gives it, whichever arrived.
    [InlineData(1, "Ok", "Item { Id = 1, Name = one }")]
    [InlineData(2, "Created", "Item { Id = 2, Name = two }")]
    public async Task Success_Arms_With_The_Same_Body_Share_EnsureSuccess(int id, string arm, string body)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        var result = await ResultAsync(client, backend, "PutAsync", id);

        Assert.Equal("Item", client.Success("ItemsPutResult"));
        Assert.Equal(arm, result.GetType().Name);
        Assert.Equal(body, EnsureSuccess(result)!.ToString());
        // The same on the task.
        var onTask = client.Type("ApiResultExtensions").GetMethods().Single(m => m.Name == "EnsureSuccess" && m.GetParameters()[0].ParameterType == client.Type("ItemsClient").GetMethod("PutAsync")!.ReturnType);
        var task = (Task)onTask.Invoke(null, [Start(client, backend, "PutAsync", [id])])!;
        await task;
        Assert.Equal(body, GeneratedResults.ResultOf(task)!.ToString());
    }

    [Fact]
    public async Task Success_Arms_With_The_Same_Body_Still_Throw_For_An_Error()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "PutAsync", 3);

        Assert.Equal("NotFound", result.GetType().Name);
        var thrown = Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result));
        Assert.Equal("ApiException", thrown.GetType().Name);
        Assert.Equal(404, Get<int>(thrown, "Status"));
    }

    [Theory]
    // The bodies of all success arms must be the same type, with the same nullability, or all none.
    [InlineData("[ProducesResponseType<Item>(200), ProducesResponseType<Item>(201)] public IActionResult Act()", "Item")]
    [InlineData("[ProducesResponseType(typeof(void), 200), ProducesResponseType(204)] public IActionResult Act()", "void")]
    // An untyped 200 on an untyped result keeps its untyped body (#321). Beside arms without a body
    // it returns object?, null for those: the owner's decision for #321.
    [InlineData("[ProducesResponseType(200), ProducesResponseType(204)] public IActionResult Act()", "object?")]
    [InlineData("[ProducesResponseType(200), ProducesResponseType(202), ProducesResponseType(204)] public IActionResult Act()", "object?")]
    [InlineData("[ProducesResponseType(200), ProducesResponseType(typeof(void), 202)] public IActionResult Act()", "object?")]
    // Untyped 200 and 202 on an untyped result: the same untyped, optional body (#321).
    [InlineData("[ProducesResponseType(200), ProducesResponseType(202)] public IActionResult Act()", "object?")]
    // Untyped bodies only: a typed body, a file included, beside none has no EnsureSuccess(),
    // and neither has an untyped body beside a typed one.
    [InlineData("[ProducesResponseType<Item>(200), ProducesResponseType(204)] public IActionResult Act()", null)]
    [InlineData("[ProducesResponseType(typeof(FileContentResult), 200), ProducesResponseType(204)] public IActionResult Act()", null)]
    [InlineData("[ProducesResponseType(200), ProducesResponseType<Item>(201)] public IActionResult Act()", null)]
    [InlineData("[ProducesResponseType(200), ProducesResponseType<Item>(201), ProducesResponseType(204)] public IActionResult Act()", null)]
    // A declared object is a declared body, not one nobody declares: none beside a 204. Merged
    // with another body (SW2004), the 200 is read by its content type, but it is not the body
    // nobody declares.
    [InlineData("public Microsoft.AspNetCore.Http.HttpResults.Results<Microsoft.AspNetCore.Http.HttpResults.Ok<Item>, Microsoft.AspNetCore.Http.HttpResults.Ok<object>, Microsoft.AspNetCore.Http.HttpResults.NoContent> Act()", null)]
    // The return type's 200 has a required object; the untyped 202 has it optional (#307).
    [InlineData("[ProducesResponseType(202), ProducesResponseType(204)] public ActionResult<object> Act()", null)]
    [InlineData("[ProducesResponseType(204)] public ActionResult<object> Act()", null)]
    // Open: the optional object of an untyped 202 on ActionResult<object> is, in the model, the
    // body nobody declares (one object, optional), and is read as one since #267. Without the 200
    // nothing tells it apart, so it shares EnsureSuccess() with the 204s.
    [InlineData("[ProducesResponseType(typeof(void), 200), ProducesResponseType(202), ProducesResponseType(204)] public ActionResult<object> Act()", "object?")]
    [InlineData("[ProducesResponseType<Item>(200), ProducesResponseType<Other>(201)] public IActionResult Act()", null)]
    [InlineData("[ProducesResponseType<Item>(201)] public ActionResult<Item?> Act()", null)]
    // An untyped 202 has the return type's body, optional (#307): another nullability than the 200.
    [InlineData("[ProducesResponseType(200), ProducesResponseType(202)] public ActionResult<Item> Act()", null)]
    public void Which_Success_Arms_Share_EnsureSuccess(string action, string? success)
    {
        var client = InlineDotNetClient.Generate($$"""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            public sealed record Item(int Id);
            public sealed record Other(string Text);

            [ApiController, Route("api/shared")]
            public class SharedController : ControllerBase
            {
                [HttpPost] {{action}} => throw new System.NotImplementedException();
            }
            """);

        Assert.Equal(success, client.Success("SharedActResult"));
        if (success is null)
            Assert.Contains("It has no <c>EnsureSuccess()</c>", client.RestClients);
    }

    [Fact]
    public async Task A_Declared_Error_Without_A_Body_Keeps_The_Text_For_The_Exception()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var task = Start(Client.Value, backend, "GetAsync", [2], clientName: "PlainClient");
        await task;
        var result = GeneratedResults.ResultOf(task)!;

        // The arm has no body of its own; the exception still has the text that arrived.
        Assert.Equal("Conflict", result.GetType().Name);
        Assert.Null(result.GetType().GetProperty("Value"));
        var thrown = Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result));
        Assert.Equal(409, Get<int>(thrown, "Status"));
        Assert.Equal("taken", Get<string>(thrown, "Body"));
    }

    [Fact]
    public async Task The_Message_Says_The_Status_And_The_Arm_And_Only_EnsureSuccess_Calls_It_No_Success()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var notFound = await ResultAsync(Client.Value, backend, "GetAsync", 4);
        var ok = await ResultAsync(Client.Value, backend, "GetAsync", 1);

        Assert.Equal("The response has status 404 (arm NotFound). It is not the success of the operation.", Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(notFound)).Message);
        // ToException() of a success arm does not call it a failure.
        var exception = (HttpRequestException)ok.GetType().GetMethod("ToException")!.Invoke(ok, null)!;
        Assert.Equal("The response has status 200 (arm Ok).", exception.Message);
    }

    [Theory]
    // A status nobody declares, an error and a success alike.
    [InlineData(3, 503, "down")]
    [InlineData(2, 202, """{"id":2,"name":"two"}""")]
    public async Task A_Status_Nobody_Declares_Is_Unexpected_And_Always_Thrown(int id, int status, string body)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "GetAsync", id);

        Assert.Equal("Unexpected", result.GetType().Name);
        Assert.Equal(status, Get<int>(result, "Status"));
        var thrown = Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result));
        Assert.Equal(status, Get<int>(thrown, "Status"));
        Assert.Equal(body, Get<string>(thrown, "Body"));
        Assert.Equal([$"trace-{id}"], Get<IReadOnlyDictionary<string, IReadOnlyList<string>>>(thrown, "Headers")["X-Trace"]);
    }

    [Fact]
    public async Task EnsureSuccess_On_The_Task_Gives_The_Success_Body()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;
        var extensions = client.Type("ApiResultExtensions");
        var onTask = extensions.GetMethods().Single(m => m.Name == "EnsureSuccess" && m.GetParameters()[0].ParameterType == client.Type("ItemsClient").GetMethod("GetAsync")!.ReturnType);

        var success = (Task)onTask.Invoke(null, [Start(client, backend, "GetAsync", [1])])!;
        await success;
        var failure = (Task)onTask.Invoke(null, [Start(client, backend, "GetAsync", [4])])!;

        Assert.Equal("Item { Id = 1, Name = one }", GeneratedResults.ResultOf(success)!.ToString());
        Assert.Equal(404, Get<int>(await Assert.ThrowsAnyAsync<HttpRequestException>(() => failure), "Status"));
    }

    [Fact]
    public async Task An_Arm_Compares_And_Prints_By_Its_Own_Members_Only()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var client = Client.Value;

        var received = await ResultAsync(client, backend, "GetAsync", 1);
        var built = Activator.CreateInstance(received.GetType(), client.Create("Item", 1, "one"))!;

        // The status, the headers and the text it was read from are not members.
        Assert.Equal(built, received);
        Assert.Equal(built.GetHashCode(), received.GetHashCode());
        Assert.Equal("Ok { Value = Item { Id = 1, Name = one } }", received.ToString());
        // An arm built in code has the status it stands for, and no headers.
        var exception = (HttpRequestException)built.GetType().GetMethod("ToException")!.Invoke(built, null)!;
        Assert.Equal(200, Get<int>(exception, "Status"));
        Assert.Empty(Get<IReadOnlyDictionary<string, IReadOnlyList<string>>>(exception, "Headers"));
    }

    [Fact]
    public async Task On_A_Modern_Target_The_Exception_Has_The_StatusCode_Of_HttpRequestException()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(ModernClient.Value, backend, "GetAsync", 4);

        Assert.Equal(HttpStatusCode.NotFound, Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result)).StatusCode);
    }

    [Fact]
    public async Task Without_The_Modern_Constructor_StatusCode_Is_Empty()
    {
        // netstandard2.0 has no constructor that takes the status: Status has it, StatusCode not.
        // An app on .NET 5, 6 or 7 uses that build of the client.
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "GetAsync", 4);

        Assert.Null(Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result)).StatusCode);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(204)]
    public async Task Every_2xx_Of_An_Action_That_Says_Nothing_About_Its_Success_Is_The_Success(int code)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "TouchAsync", code);

        Assert.Equal("Ok", result.GetType().Name);
        Assert.Null(EnsureSuccess(result));
        // The status that arrived, not the 200 the arm stands for.
        var exception = (HttpRequestException)result.GetType().GetMethod("ToException")!.Invoke(result, null)!;
        Assert.Equal(code, Get<int>(exception, "Status"));
    }

    [Fact]
    public async Task Another_Status_Of_That_Action_Is_Thrown()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var result = await ResultAsync(Client.Value, backend, "TouchAsync", 500);

        Assert.Equal("Unexpected", result.GetType().Name);
        Assert.Equal(500, Get<int>(Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result)), "Status"));
    }

    [Fact]
    public async Task A_File_In_An_Arm_That_Is_Thrown_Is_Disposed()
    {
        // On a local port, with the response kept: its content throws once it is disposed.
        await using var backend = await InlineBackend.HostAsync(Backend, listen: true);
        var kept = new KeptResponse(new HttpClientHandler());
        var task = Start(Client.Value, backend, "PaperAsync", [2], handler: kept);
        await task;
        var result = GeneratedResults.ResultOf(task)!;
        Assert.Equal("FileResponse", Get<object>(result, "Value").GetType().Name);

        var thrown = Assert.ThrowsAny<HttpRequestException>(() => EnsureSuccess(result));

        Assert.Equal(409, Get<int>(thrown, "Status"));
        // The client did not read the body as text.
        Assert.Null(Get<string?>(thrown, "Body"));
        Assert.True(await IsDisposedAsync(kept.Response!));
    }

    private static async Task<bool> IsDisposedAsync(HttpResponseMessage response)
    {
        try
        {
            await response.Content.ReadAsByteArrayAsync().WaitAsync(TimeSpan.FromSeconds(2));
            return false;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>Keeps the response the client got, to ask afterwards whether it was disposed.</summary>
    private sealed class KeptResponse(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public HttpResponseMessage? Response { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Response = await base.SendAsync(request, cancellationToken);
    }

    [Fact]
    public async Task A_File_That_Is_The_Success_Is_Handed_Out_Open()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var file = EnsureSuccess(await ResultAsync(Client.Value, backend, "ReportAsync"))!;

        Assert.Equal("report.pdf", Get<string>(file, "FileName"));
        Assert.Equal(0x25, Get<Stream>(file, "Content").ReadByte());
        ((IDisposable)file).Dispose();
    }

    [Fact]
    public void A_Type_Of_The_Backend_Named_Like_The_Client_Types_Keeps_Working()
    {
        // The contracts are imported into the Rest namespace; the client names its own types with global::.
        var client = InlineDotNetClient.Generate("""
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            public sealed record ApiResult(string Text);
            public sealed record ApiException(int Code);

            [ApiController, Route("api/named")]
            public class NamedController : ControllerBase
            {
                [HttpGet("result")] public ActionResult<ApiResult> Result() => new ApiResult("x");
                [HttpGet("exception")] public ActionResult<ApiException> Exception() => new ApiException(1);
            }
            """);

        Assert.Equal("ApiResult", client.Success("NamedResultResult"));
        Assert.Equal("ApiException", client.Success("NamedExceptionResult"));
        Assert.Contains("public abstract record NamedResultResult : global::Backend.Client.ApiResult", client.RestClients);
    }

    [Fact]
    public async Task A_Cancelled_Call_Throws_As_Before_And_No_ApiException()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(Client.Value, backend, "GetAsync", [1], cancelled.Token));

        // The cancellation of HttpClient itself: no arm was read, so there is no ApiException.
        Assert.NotEqual("ApiException", thrown.GetType().Name);
        Assert.NotEqual("ApiException", thrown.InnerException?.GetType().Name);
    }
}
