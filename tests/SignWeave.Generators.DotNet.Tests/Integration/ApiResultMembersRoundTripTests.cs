using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #405: the status, the headers, whether it is a success, the problem and the validation errors
/// on every result of the .NET client, so that code that handles the results of several operations
/// alike needs no exception to read them. The code that reads them is written as a caller writes
/// it and compiled with the generated client.
/// </summary>
public sealed class ApiResultMembersRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Crate(int Id, string Title);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/crates")]
        public class CratesController : ControllerBase
        {
            // 200 and 400 declared; 202 and 503 nobody declares.
            [HttpGet("{id:int}"), ProducesResponseType<Crate>(200), ProducesResponseType<ValidationProblemDetails>(400)]
            public IActionResult Get(int id)
            {
                Response.Headers["X-Trace"] = "trace-" + id;
                if (id == 1) return Ok(new Crate(1, "one"));
                if (id == 2) return StatusCode(202, new Crate(2, "two"));
                if (id == 3) return Problem(statusCode: 503, title: "Closed");
                // What a proxy answers in front of the backend.
                if (id == 6) return new ContentResult { StatusCode = 400, ContentType = "text/html", Content = "<h1>Refused</h1>" };
                ModelState.AddModelError("Weight", "is unknown");
                ModelState.AddModelError("Weight", "is odd");
                return ValidationProblem(title: "Refused");
            }

            [HttpDelete("{id:int}"), ProducesResponseType(204)]
            public IActionResult Remove(int id)
            {
                Response.Headers["X-Trace"] = "trace-" + id;
                return NoContent();
            }

            // Says nothing about its success (SW2006): every 2xx is its success.
            [HttpPost("touch")]
            public IActionResult Touch() => StatusCode(202);
        }
        """;

    private const string Consumer = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Net.Http;
        using System.Text.Json;
        using System.Threading.Tasks;
        using Backend.Client;
        using Backend.Client.Contracts;
        using Backend.Client.Rest;

        public static class Caller
        {
            // One method for the results of every operation.
            public static string Say(ApiResult result)
            {
                IReadOnlyDictionary<string, IReadOnlyList<string>> headers = result.Headers;
                IReadOnlyDictionary<string, IReadOnlyList<string>>? errors = result.ValidationErrors;
                var trace = headers.TryGetValue("x-trace", out var values) ? values[0] : "no trace";
                return $"{result.GetType().Name} {result.Status} {result.IsSuccess} {trace} {result.Problem?.Title ?? "no problem"} {(errors is null ? "no errors" : string.Join(",", errors["Weight"]))}";
            }

            public static async Task<string[]> CallsAsync(HttpClient http)
            {
                var crates = new CratesClient(http);
                return new[]
                {
                    Say(await crates.GetAsync(1)),
                    Say(await crates.RemoveAsync(5)),
                    Say(await crates.GetAsync(4)),
                    Say(await crates.GetAsync(3)),
                    Say(await crates.GetAsync(2)),
                    Say(await crates.TouchAsync()),
                };
            }

            // The members agree with those of the exception, and are read once.
            public static async Task<bool> AgreesAsync(HttpClient http)
            {
                var result = await new CratesClient(http).GetAsync(4);
                var error = result.ToException();
                return ReferenceEquals(result.Problem, result.Problem) && ReferenceEquals(result.ValidationErrors, result.ValidationErrors)
                    && error.Status == result.Status && ReferenceEquals(error.Headers, result.Headers)
                    && error.Problem!.Title == result.Problem!.Title && error.ValidationErrors!["Weight"].SequenceEqual(result.ValidationErrors!["Weight"]);
            }

            public static string[] BuiltInCode() => new[]
            {
                Say(new CratesGetResult.Ok(new Crate(1, "one"))),
                Say(new CratesGetResult.BadRequest(new ValidationProblemDetails(null, "Refused", 400, null, null, new Dictionary<string, string[]> { ["Weight"] = new[] { "is unknown" } }))),
                Say(new CratesGetResult.Unexpected(200, "")),
            };

            public static async Task<string[]> UnexpectedAsync(HttpClient http)
            {
                var received = (CratesGetResult.Unexpected)await new CratesClient(http).GetAsync(2);
                var changed = received with { Status = 504, Json = null };
                ApiResult asBase = changed;
                var (status, body) = changed;
                return new[]
                {
                    (received with { Json = null }).ToString(),
                    changed.ToString(),
                    $"{changed.Status} {asBase.Status} {changed.ToException().Status} {status} {body == received.Body} {asBase.Headers["X-Trace"][0]}",
                    // The original is as it was.
                    $"{received.Status} {((ApiResult)received).Status}",
                    // Two are equal by status and text, as before.
                    $"{changed == new CratesGetResult.Unexpected(504, received.Body)} {changed == received} {changed.GetHashCode() == new CratesGetResult.Unexpected(504, received.Body).GetHashCode()}",
                    (changed with { Body = "gone" }).ToString(),
                };
            }

            // A copy reads its problem from its own members.
            public static string[] Copies()
            {
                static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;
                var closed = new CratesGetResult.Unexpected(503, "") { Json = Json("{\"title\":\"Closed\"}") };
                var before = closed.Problem?.Title;
                var copy = closed with { Json = Json("{\"title\":\"Down\",\"errors\":{\"Weight\":[\"a\"]}}") };
                return new[] { $"{before} {copy.Problem?.Title} {copy.ValidationErrors?.Count} {closed.Problem?.Title} {closed.ValidationErrors?.Count.ToString() ?? "none"}" };
            }

            // So does a copy of an arm that came from a response, whose text the client holds.
            public static async Task<string[]> ReceivedCopiesAsync(HttpClient http)
            {
                var crates = new CratesClient(http);
                var received = (CratesGetResult.BadRequest)await crates.GetAsync(4);
                var masked = received with { Value = received.Value! with { Title = "Masked", Errors = new Dictionary<string, string[]> { ["Weight"] = new[] { "is wrong" } } } };
                var html = (CratesGetResult.BadRequest)await crates.GetAsync(6);
                return new[]
                {
                    Say(masked),
                    Say(received with { Value = null }),
                    // The exception of the copy says the same.
                    $"{masked.ToException().Problem!.Title} {masked.ToException().ValidationErrors!["Weight"][0]}",
                    Say(received with { }),
                    // The content type says something about the text, and nothing about another value.
                    Say(html),
                    Say(html with { Value = masked.Value }),
                    // The original is as it was.
                    Say(received),
                };
            }

            // An arm with a body, one without, and the catch-all arm, each from a response.
            public static async Task<object[]> ArmsAsync(HttpClient http)
            {
                var crates = new CratesClient(http);
                return new object[] { await crates.GetAsync(1), await crates.RemoveAsync(5), (CratesGetResult.Unexpected)await crates.GetAsync(2) with { Json = null } };
            }

            public static async Task<string[]> PrintedAsync(HttpClient http)
            {
                var ok = await new CratesClient(http).GetAsync(1);
                var built = new CratesGetResult.Ok(new Crate(1, "one"));
                CratesGetResult unexpected = new CratesGetResult.Unexpected(503, "down");
                return new[]
                {
                    ok.ToString(),
                    $"{ok == built} {ok.GetHashCode() == built.GetHashCode()}",
                    (await new CratesClient(http).RemoveAsync(5)).ToString(),
                    // As JSON, an arm has its own members, as before: no headers in a log.
                    JsonSerializer.Serialize<object>(ok),
                    JsonSerializer.Serialize<object>(unexpected),
                    // And it can be read again.
                    $"{JsonSerializer.Deserialize<CratesGetResult.Unexpected>(JsonSerializer.Serialize<object>(unexpected)) == unexpected} {JsonSerializer.Deserialize<CratesGetResult.Ok>(JsonSerializer.Serialize<object>(ok)) == ok}",
                };
            }
        }
        """;

    private static readonly Lazy<Type> Caller = new(() => InlineDotNetClient.Generate(Backend).CompileWith(Consumer).GetType("Caller")!);

    private static async Task<T> CallAsync<T>(string method)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        return await (Task<T>)Caller.Value.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [http])!;
    }

    private static string[] Call(string method) => (string[])Caller.Value.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;

    [Fact]
    public async Task Every_Result_Says_Its_Status_Its_Headers_And_Whether_It_Is_A_Success()
        => Assert.Equal(
            [
                // The body has a title, and is no problem.
                "Ok 200 True trace-1 no problem no errors",
                "NoContent 204 True trace-5 no problem no errors",
                "BadRequest 400 False trace-4 Refused is unknown,is odd",
                "Unexpected 503 False trace-3 Closed no errors",
                // A 2xx nobody declares is no success, as EnsureSuccess() has it.
                "Unexpected 202 False trace-2 no problem no errors",
                // The arm of every 2xx has the status that arrived.
                "Ok 202 True no trace no problem no errors",
            ],
            await CallAsync<string[]>("CallsAsync"));

    [Fact]
    public async Task The_Members_Agree_With_Those_Of_The_Exception()
        => Assert.True(await CallAsync<bool>("AgreesAsync"));

    [Fact]
    public void An_Arm_Built_In_Code_Has_The_Status_It_Stands_For_And_No_Headers()
        => Assert.Equal(
            [
                "Ok 200 True no trace no problem no errors",
                "BadRequest 400 False no trace Refused is unknown",
                "Unexpected 200 False no trace no problem no errors",
            ],
            Call("BuiltInCode"));

    [Fact]
    public async Task Unexpected_Prints_And_Changes_As_Before_And_Both_Status_Members_Agree()
        => Assert.Equal(
            [
                """Unexpected { Status = 202, Body = {"id":2,"title":"two"}, Json =  }""",
                """Unexpected { Status = 504, Body = {"id":2,"title":"two"}, Json =  }""",
                "504 504 504 504 True trace-2",
                "202 202",
                "True False True",
                "Unexpected { Status = 504, Body = gone, Json =  }",
            ],
            await CallAsync<string[]>("UnexpectedAsync"));

    [Fact]
    public void A_Copy_Reads_Its_Problem_From_Its_Own_Members()
        => Assert.Equal(["Closed Down 1 Closed none"], Call("Copies"));

    [Fact]
    public async Task A_Copy_Of_An_Arm_That_Was_Received_Reads_Its_Problem_From_Its_Own_Members()
        => Assert.Equal(
            [
                "BadRequest 400 False trace-4 Masked is wrong",
                "BadRequest 400 False trace-4 no problem no errors",
                "Masked is wrong",
                "BadRequest 400 False trace-4 Refused is unknown,is odd",
                "BadRequest 400 False trace-6 no problem no errors",
                "BadRequest 400 False trace-6 Masked is wrong",
                "BadRequest 400 False trace-4 Refused is unknown,is odd",
            ],
            await CallAsync<string[]>("ReceivedCopiesAsync"));

    [Fact]
    public async Task An_Arm_Compares_Prints_And_Serializes_By_Its_Own_Members_Only()
        => Assert.Equal(
            [
                "Ok { Value = Crate { Id = 1, Title = one } }",
                "True True",
                "NoContent { }",
                """{"Value":{"Id":1,"Title":"one"}}""",
                """{"Status":503,"Body":"down","Json":null}""",
                "True True",
            ],
            await CallAsync<string[]>("PrintedAsync"));

    /// <summary>Newtonsoft.Json does not know <c>[JsonIgnore]</c> of System.Text.Json: it follows <c>[IgnoreDataMember]</c>.</summary>
    [Fact]
    public async Task Newtonsoft_Json_Writes_The_Own_Members_Of_An_Arm_Only()
        => Assert.Equal(
            [
                """{"Value":{"Id":1,"Title":"one"}}""",
                "{}",
                """{"Status":202,"Body":"{\"id\":2,\"title\":\"two\"}","Json":null}""",
            ],
            (await CallAsync<object[]>("ArmsAsync")).Select(arm => Newtonsoft.Json.JsonConvert.SerializeObject(arm)));

    /// <summary>Several bodies of one status, each of a type named like a member of the base.</summary>
    private const string Named = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Status(int Level);
        public sealed record Headers(string Names);
        public sealed record IsSuccess(bool Yes);
        public sealed record Problem(string Reason);
        public sealed record ValidationErrors(int Count);
        public sealed record HeldBody(string Text);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/named")]
        public class NamedController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<NoContent, BadRequest<Status>, BadRequest<Headers>, BadRequest<IsSuccess>, BadRequest<Problem>, BadRequest<ValidationErrors>> Get(int id) => id switch
            {
                1 => TypedResults.BadRequest(new Status(7)),
                2 => TypedResults.BadRequest(new Headers("a,b")),
                3 => TypedResults.BadRequest(new IsSuccess(true)),
                4 => TypedResults.BadRequest(new Problem("full")),
                5 => TypedResults.BadRequest(new ValidationErrors(2)),
                _ => TypedResults.NoContent(),
            };

            [HttpGet("other")]
            public Results<NoContent, BadRequest<HeldBody>, BadRequest<Status>> Other() => TypedResults.BadRequest(new HeldBody("held"));
        }
        """;

    [Theory]
    [InlineData(1, "Status2", "Status { Level = 7 }")]
    [InlineData(2, "Headers2", "Headers { Names = a,b }")]
    [InlineData(3, "IsSuccess2", "IsSuccess { Yes = True }")]
    [InlineData(4, "Problem2", "Problem { Reason = full }")]
    [InlineData(5, "ValidationErrors2", "ValidationErrors { Count = 2 }")]
    public async Task A_Body_Named_Like_A_Member_Of_Every_Result_Gets_A_Number(int id, string member, string body)
    {
        var client = InlineDotNetClient.Generate(Named);
        await using var backend = await InlineBackend.HostAsync(Named);

        // No member hides one of the base (CS0108).
        Assert.Empty(GeneratedCodeCompiler.Problems(client.RestFiles()));
        var (_, result) = await client.ResultAsync(backend, "NamedClient", "GetAsync", id);

        Assert.Equal("BadRequest", result!.GetType().Name);
        Assert.Equal(body, result.GetType().GetProperty(member)!.GetValue(result)!.ToString());
        Assert.Equal(400, result.GetType().GetProperty("Status")!.GetValue(result));
        Assert.Equal(false, result.GetType().GetProperty("IsSuccess")!.GetValue(result));
    }

    /// <summary>What the client keeps for itself takes no name from a type of the backend.</summary>
    [Fact]
    public async Task Only_The_Public_Members_Of_Every_Result_Are_Reserved()
    {
        var client = InlineDotNetClient.Generate(Named);
        await using var backend = await InlineBackend.HostAsync(Named);

        var (_, result) = await client.ResultAsync(backend, "NamedClient", "OtherAsync");

        Assert.Equal(["HeldBody", "Status2"], result!.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(p => p.Name));
        Assert.Equal("HeldBody { Text = held }", result.GetType().GetProperty("HeldBody")!.GetValue(result)!.ToString());
    }
}
