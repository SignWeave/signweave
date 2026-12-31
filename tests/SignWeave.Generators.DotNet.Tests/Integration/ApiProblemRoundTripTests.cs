using System.Reflection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #404: <c>Problem</c> and <c>ValidationErrors</c> of an <c>ApiException</c>, whatever operation
/// failed. The answers and what a client says of them are those of <see cref="ApiProblemBackends"/>,
/// which the TypeScript client is held to as well. The code that reads them is written as a caller
/// writes it and compiled with the generated client.
/// </summary>
public sealed class ApiProblemRoundTripTests
{
    /// <summary>The start of a consumer: what an error says of its problem, and an open class <c>Caller</c>.</summary>
    private const string Said = """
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
            // What an error says of its problem and its validation errors, as the TypeScript test writes it.
            public static string Say(ApiException error)
            {
                ApiProblem? problem = error.Problem;
                IReadOnlyDictionary<string, IReadOnlyList<string>>? errors = error.ValidationErrors;
                if (problem is null) return errors is null ? "none" : "errors without a problem";
                var said = new List<string>();
                if (problem.Type is not null) said.Add("type=" + problem.Type);
                if (problem.Title is not null) said.Add("title=" + problem.Title);
                if (problem.Status is not null) said.Add("status=" + problem.Status);
                if (problem.Detail is not null) said.Add("detail=" + problem.Detail);
                if (problem.Instance is not null) said.Add("instance=" + problem.Instance);
                said.AddRange(problem.Extensions.Keys.Select(k => "+" + k));
                var fields = errors is null ? "none" : errors.Count == 0 ? "empty" : string.Join(" ", errors.Select(f => f.Key + "=[" + string.Join(",", f.Value) + "]"));
                return string.Join(" ", said) + " | " + fields;
            }

        """;

    private const string Consumer = Said + """

            public static async Task<string> AnswerAsync(HttpClient http, string arm, string? media, string? text)
            {
                var answers = new AnswersClient(http);
                ApiResult result = arm switch
                {
                    "declared" => await answers.DeclaredAsync(media, text),
                    "undeclared" => await answers.UndeclaredAsync(media, text),
                    "untyped" => await answers.UntypedAsync(media, text),
                    "bodiless" => await answers.BodilessAsync(media, text),
                    "words" => await answers.WordsAsync(media, text),
                    "forms" => await answers.FormsAsync(media, text),
                    "success" => await answers.SuccessAsync(media, text),
                    _ => await answers.AcceptedAsync(media, text),
                };
                return Say(result.ToException());
            }

            public static async Task<string> FrameworkAsync(HttpClient http, string action)
            {
                var berths = new BerthsClient(http);
                try
                {
                    _ = action switch
                    {
                        "refused" => await berths.RefusedAsync().EnsureSuccess(),
                        "taken" => await berths.TakenAsync().EnsureSuccess(),
                        "takenTyped" => await berths.TakenTypedAsync().EnsureSuccess(),
                        _ => await berths.ClosedAsync().EnsureSuccess(),
                    };
                    return "no error";
                }
                catch (ApiException error)
                {
                    // Read once, on the first use.
                    var once = ReferenceEquals(error.Problem, error.Problem) && ReferenceEquals(error.ValidationErrors, error.ValidationErrors);
                    return error.Status + " " + once + " " + Say(error);
                }
            }

            public static string[] BuiltInCode()
            {
                static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;
                var headers = new Dictionary<string, IReadOnlyList<string>> { ["content-type"] = new[] { "application/problem+json" } };
                return new[]
                {
                    // A test double: a declared arm with a typed body, and the catch-all arm with its JSON.
                    "declared " + Say(new BerthsTakenResult.Conflict(new ProblemDetails(null, "Taken", 409, null, null)).ToException()),
                    "validation " + Say(new BerthsRefusedResult.BadRequest(new ValidationProblemDetails(null, "Refused", 400, null, null, new Dictionary<string, string[]> { ["Name"] = new[] { "too short" } })).ToException()),
                    "form " + Say(new AnswersFormsResult.BadRequest(Notice: new Notice("Taken", null)).ToException()),
                    "other form " + Say(new AnswersFormsResult.BadRequest(Refusal: new Refusal("taken")).ToException()),
                    "untyped " + Say(new AnswersUntypedResult.BadRequest(new Berth(1, "Taken")).ToException()),
                    "untyped JSON " + Say(new AnswersUntypedResult.BadRequest(Json("{\"title\":\"Taken\"}")).ToException()),
                    "catch-all " + Say(new BerthsTakenResult.Unexpected(503, "") { Json = Json("{\"title\":\"Closed\"}") }.ToException()),
                    // The text alone is no JSON: the client sets Json where the response says it is.
                    "text " + Say(new BerthsTakenResult.Unexpected(503, "{\"title\":\"Closed\"}").ToException()),
                    "no body " + Say(new AnswersBodilessResult.BadRequest().ToException()) + " " + Say(new AnswersWordsResult.BadRequest("Taken").ToException()) + " " + Say(new BerthsTakenResult.Conflict(null).ToException()),
                    "success " + Say(new BerthsTakenResult.Ok(new Berth(1, "North")).ToException()),
                    // An exception written by hand has its text, and its headers where it was given some.
                    "by hand " + Say(new ApiException(409, "{\"title\":\"Taken\"}")),
                    "by hand, headers " + Say(new ApiException(409, "{\"code\":\"taken\"}", headers)),
                    "by hand, nothing " + Say(new ApiException(409, null)),
                    // With the media type of a problem the server's word counts: a member of another type is none.
                    "strange " + Say(new ApiException(409, "{\"title\":5,\"status\":\"x\",\"detail\":\"d\"}", headers)),
                    // Half a character is no valid text: the status is none, and the problem stays.
                    "broken text " + Say(new ApiException(409, "{\"status\":\"\\ud800\",\"detail\":\"d\"}", headers)),
                };
            }
        }
        """;

    /// <summary>The calls of <see cref="ApiProblemBackends.TextNumbersSource"/>.</summary>
    private const string TextNumbersConsumer = Said + """

            public static async Task<string> CallAsync(HttpClient http, string action)
            {
                var berths = new BerthsClient(http);
                ApiResult result = action switch
                {
                    "empty" => await berths.EmptyAsync(),
                    "own" => await berths.OwnAsync(),
                    "closed" => await berths.ClosedAsync(),
                    "invalid" => await berths.InvalidAsync(new Draft(null)),
                    "typedProblem" => await berths.TypedProblemAsync(),
                    _ => await berths.TypedOwnAsync(),
                };
                var error = result.ToException();
                return error.Status + " " + error.Headers["Content-Type"][0].Split(';')[0] + " -> " + Say(error);
            }
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(ApiProblemBackends.Source));

    private static readonly Lazy<Type> Caller = new(() => Client.Value.CompileWith(Consumer).GetType("Caller")!);

    /// <summary>What <c>Caller</c> says of the answer to each case.</summary>
    private static async Task<List<string>> SayEachAsync(IEnumerable<(string Arm, string? Media, string? Text)> cases)
    {
        await using var backend = await InlineBackend.HostAsync(ApiProblemBackends.Source);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var said = new List<string>();
        foreach (var (arm, media, text) in cases)
            said.Add(Line(arm, media, text, await (Task<string>)Invoke("AnswerAsync", http, arm, media, text)));
        return said;
    }

    private static object Invoke(string method, params object?[] arguments)
        => Caller.Value.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, arguments)!;

    private static string Line(string arm, string? media, string? text, string said) => $"{arm} {media ?? "null"} {text ?? "null"} -> {said}";

    [Fact]
    public async Task An_Error_Has_The_Problem_By_One_Rule_Whatever_Its_Arm()
    {
        var expected = (from arm in ApiProblemBackends.ShowingArms.Concat(ApiProblemBackends.SilentArms)
                        from a in ApiProblemBackends.Answers
                        select (Arm: arm, a.Media, a.Text, a.Said)).ToList();

        var said = await SayEachAsync(expected.Select(e => (e.Arm, (string?)e.Media, (string?)e.Text)));

        Assert.Equal(expected.Select(e => Line(e.Arm, e.Media, e.Text, e.Said)), said);
    }

    [Fact]
    public async Task Without_A_Content_Type_Only_A_Declared_Body_Is_Tried()
    {
        const string Text = """{"title":"Taken"}""";

        var said = await SayEachAsync(ApiProblemBackends.WithoutContentType.Select(c => (c.Arm, (string?)null, (string?)Text)));

        Assert.Equal(ApiProblemBackends.WithoutContentType.Select(c => Line(c.Arm, null, Text, c.Said)), said);
    }

    [Fact]
    public async Task A_Success_Has_No_Problem_And_A_2xx_Nobody_Declares_Only_By_Its_Media_Type()
    {
        const string Text = """{"id":1,"title":"North"}""";

        var said = await SayEachAsync(ApiProblemBackends.Successes.Select(s => (s.Arm, (string?)s.Media, (string?)Text)));

        Assert.Equal(ApiProblemBackends.Successes.Select(s => Line(s.Arm, s.Media, Text, s.Said)), said);
    }

    [Fact]
    public async Task The_Problems_Of_The_Framework_Arrive()
    {
        await using var backend = await InlineBackend.HostAsync(ApiProblemBackends.Source);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };

        var said = new List<string>();
        foreach (var (action, _, _) in ApiProblemBackends.Framework)
            said.Add(action + " " + await (Task<string>)Invoke("FrameworkAsync", http, action));

        Assert.Equal(ApiProblemBackends.Framework.Select(f => $"{f.Action} {f.Status} True {f.Said}"), said);
    }

    [Fact]
    public async Task A_Backend_That_Writes_Numbers_As_Strings_Has_Problems_With_A_Number()
    {
        var call = InlineDotNetClient.Generate(ApiProblemBackends.TextNumbersSource).CompileWith(TextNumbersConsumer).GetType("Caller")!.GetMethod("CallAsync")!;
        await using var backend = await InlineBackend.HostAsync(ApiProblemBackends.TextNumbersSource);
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };

        var said = new List<string>();
        foreach (var (action, _, _, _) in ApiProblemBackends.TextNumbers)
            said.Add(action + " " + await (Task<string>)call.Invoke(null, [http, action])!);

        Assert.Equal(ApiProblemBackends.TextNumbers.Select(t => $"{t.Action} {t.Status} {t.Media} -> {t.Said}"), said);
    }

    [Fact]
    public void An_Arm_Built_In_Code_Has_The_Problem_Of_Its_Value()
        => Assert.Equal(
            [
                "declared title=Taken status=409 | none",
                "validation title=Refused status=400 +errors | Name=[too short]",
                "form title=Taken +remark | none",
                "other form none",
                "untyped title=Taken +id | none",
                "untyped JSON title=Taken | none",
                "catch-all title=Closed | none",
                "text none",
                "no body none none none",
                "success none",
                "by hand title=Taken | none",
                "by hand, headers +code | none",
                "by hand, nothing none",
                "strange detail=d | none",
                "broken text detail=d | none",
            ],
            (string[])Invoke("BuiltInCode"));
}
