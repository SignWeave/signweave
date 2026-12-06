using Microsoft.AspNetCore.Mvc;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #205: an action whose return type is a concrete MVC result class (<c>OkObjectResult</c>,
/// <c>NoContentResult</c>, …). The first tests pin what ASP.NET Core answers for such classes
/// and which of them the framework has; the others hold the extractor and the generated .NET
/// client to it for <see cref="InlineBackends.ResultClasses"/>.
/// </summary>
public sealed class MvcResultClassesTests
{
    [Theory]
    // A class with a fixed status and no value answers that status and nothing else …
    [InlineData("GET", "/api/results/ok", "200  ")]
    [InlineData("DELETE", "/api/results/gone", "204  ")]
    [InlineData("GET", "/api/results/empty", "200  ")]
    // … but an error status is filled with a ProblemDetails under [ApiController].
    [InlineData("GET", "/api/results/missing", "404 application/problem+json status=404")]
    [InlineData("GET", "/api/results/conflict", "409 application/problem+json status=409")]
    // A class with a value writes what the action hands it at run time.
    [InlineData("GET", "/api/results/item", "200 application/json {\"id\":1}")]
    [InlineData("POST", "/api/results/made", "201 application/json [\"Made\"]")]
    [InlineData("GET", "/api/results/json", "200 application/json {\"id\":3}")]
    [InlineData("GET", "/api/results/object", "202 application/json {\"id\":4}")]
    [InlineData("GET", "/api/results/missing-item", "404 application/json {\"id\":5}")]
    // An error status as the only answer (#241).
    [InlineData("GET", "/api/results/removed", "404 application/problem+json status=404")]
    [InlineData("GET", "/api/results/refused", "422 application/problem+json status=422")]
    // An error class with a value writes the value, as text or as JSON.
    [InlineData("GET", "/api/results/bad", "400 text/plain x")]
    [InlineData("GET", "/api/results/taken", "409 application/json {\"id\":6}")]
    // Without [ApiController] an error status stays empty.
    [InlineData("GET", "/plain/results/missing", "404  ")]
    [InlineData("DELETE", "/plain/results/gone", "204  ")]
    [InlineData("GET", "/plain/results/removed", "404  ")]
    public async Task A_Result_Class_Answers_Its_Status(string method, string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultClasses);

        using var response = await backend.Http.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));
        var body = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
            body = "status=" + System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("status").GetInt32();

        Assert.Equal(answer, $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {body}");
    }

    /// <summary>
    /// Every public result class of MVC, with what an instance says about itself: the status it
    /// is constructed with, and whether it carries a value that is only known at run time.
    /// </summary>
    private static IEnumerable<(Type Type, int? Status, bool HasValue)> FrameworkResultClasses()
    {
        var assemblies = new[] { typeof(ControllerBase).Assembly, typeof(ViewResult).Assembly, typeof(Microsoft.AspNetCore.Mvc.RazorPages.PageResult).Assembly };
        foreach (var type in assemblies.SelectMany(a => a.GetExportedTypes()).Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IActionResult).IsAssignableFrom(t)))
        {
            if (typeof(FileResult).IsAssignableFrom(type))
                continue;

            // The constructor with the fewest parameters that accepts placeholder arguments.
            object? instance = null;
            foreach (var constructor in type.GetConstructors().OrderBy(c => c.GetParameters().Length))
            {
                try
                {
                    instance = constructor.Invoke(constructor.GetParameters()
                        .Select(p => p.ParameterType == typeof(string) ? "x" : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
                        .ToArray());
                    break;
                }
                catch (System.Reflection.TargetInvocationException)
                {
                }
            }

            yield return instance switch
            {
                // StatusCodeResult itself takes its status as an argument.
                StatusCodeResult result when type != typeof(StatusCodeResult) => (type, result.StatusCode, false),
                ObjectResult result => (type, result.StatusCode, true),
                EmptyResult => (type, 200, false),
                _ => (type, null, false),
            };
        }
    }

    /// <summary>The result classes that navigate (#335): <c>SW2028</c>, not <c>SW2006</c>.</summary>
    private static readonly HashSet<Type> Navigations =
    [
        typeof(ChallengeResult), typeof(LocalRedirectResult), typeof(RedirectResult), typeof(RedirectToActionResult),
        typeof(RedirectToPageResult), typeof(RedirectToRouteResult), typeof(SignInResult), typeof(SignOutResult),
    ];

    [Fact]
    public void The_Extractor_Knows_Every_Result_Class_Of_The_Framework()
    {
        var classes = FrameworkResultClasses().OrderBy(c => c.Type.FullName, StringComparer.Ordinal).ToList();
        Assert.Contains(classes, c => c.Type == typeof(NoContentResult) && c is { Status: 204, HasValue: false });
        Assert.Contains(classes, c => c.Type == typeof(OkObjectResult) && c is { Status: 200, HasValue: true });
        Assert.Contains(classes, c => c.Type == typeof(JsonResult) && c.Status is null);

        // One action per class, on a controller without [ApiController], so that an error
        // status has no ProblemDetails.
        var actions = string.Join("\n", classes.Select((c, i) => $"    [HttpGet(\"a{i}\")] public {c.Type.FullName} A{i}() => throw null!;"));
        var extraction = SymbolExtractor.ExtractFromCompilation(
            InlineBackend.Compile($$"""
                using Microsoft.AspNetCore.Mvc;

                namespace Backend;

                [Route("api/all")]
                public class AllController : ControllerBase
                {
                {{actions}}
                }
                """),
            new ExtractionOptions { GeneratorVersion = "0.1.0-test", SourceProjectName = "Backend", Target = "dotnet" });
        var operations = Assert.Single(extraction.Model.Rest).Operations.ToDictionary(o => o.Name);
        var unknownSuccess = extraction.Diagnostics.Where(d => d.Code == "SW2006").Select(d => d.Subject).ToHashSet();
        var navigation = extraction.Diagnostics.Where(d => d.Code == "SW2028").Select(d => d.Subject).ToHashSet();

        Assert.All(classes.Select((c, i) => (Class: c, Name: $"A{i}")), action =>
        {
            var (type, status, hasValue) = action.Class;
            var arm = Assert.Single(operations[action.Name].Responses);
            // No class is typed as a body of that class: the body is none, or not known; an error
            // status with a value has that value, of a type only the action's code knows (#241),
            // and so has a success status with a value, or one only the action knows (#267).
            // A StatusCodeResult never writes a body, whatever status the action gives it.
            if (hasValue || (status is null && !typeof(StatusCodeResult).IsAssignableFrom(type)))
                Assert.True(arm.BodyTypes is [SignWeave.Core.IR.PrimitiveRef { Kind: SignWeave.Core.IR.PrimitiveKind.Object }], type.Name);
            else
                Assert.True(arm.BodyTypes.Count == 0, type.Name);
            // The status the class has; 200 stands in where it is only known at run time.
            Assert.True((status ?? 200) == arm.StatusCode, $"{type.Name}: {arm.StatusCode}");
            // What is written is unknown unless the class has a status and no value. A redirect, a
            // challenge, a sign-in or a sign-out gets SW2028 instead, which says what it answers (#335).
            var saysAll = status is not null && !hasValue;
            var navigates = Navigations.Contains(type);
            Assert.True(unknownSuccess.Contains("All." + action.Name) == (!saysAll && !navigates), type.Name);
            Assert.True(navigation.Contains("All." + action.Name) == navigates, type.Name);
        });
        Assert.DoesNotContain(extraction.Diagnostics, d => d.Code == "SW4002");
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.ResultClasses));

    [Fact]
    public void A_Result_Class_Is_Not_Typed_As_A_Body()
    {
        var client = Client.Value;

        // As a word: the result of an operation Results.Object is ResultsObjectResult.
        Assert.DoesNotMatch(@"\bObjectResult\b", client.RestClients);
        Assert.DoesNotMatch(@"\bNoContentResult\b", client.RestClients);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW4002");
        // The classes with a value say nothing about it; an annotation for their status does
        // (Made), one for another status does not (MissingItem).
        Assert.Equal(
            ["Results.Bad", "Results.Item", "Results.Json", "Results.MissingItem", "Results.Object", "Results.Taken"],
            client.Diagnostics.Where(d => d.Code == "SW2006").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Equal("void", client.Success("ResultsGoneResult"));
        Assert.Equal("void", client.Success("ResultsOkResult"));
        Assert.Equal("string[]", client.Success("ResultsMadeResult"));
        // An error status under [ApiController] has the ProblemDetails the framework writes.
        Assert.Contains("public sealed record NotFound(global::Backend.Client.Contracts.ProblemDetails? Value) : ResultsMissingResult(404);", client.RestClients);
    }

    [Theory]
    [InlineData("GoneAsync", "DELETE /api/results/gone")]
    [InlineData("OkAsync", "GET /api/results/ok")]
    [InlineData("EmptyAsync", "GET /api/results/empty")]
    [InlineData("MadeAsync", "POST /api/results/made → Made")]
    public async Task The_Client_Reads_What_A_Result_Class_Answers(string method, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultClasses);

        Assert.Equal(answer, await Client.Value.CallAsync(backend, "ResultsClient", method));
    }

    [Fact]
    public async Task The_Client_Reads_The_ProblemDetails_Of_An_Error_Status()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultClasses);

        var answer = await Client.Value.CallAsync(backend, "ResultsClient", "MissingAsync");

        Assert.StartsWith("GET /api/results/missing → NotFound { Value = ProblemDetails {", answer);
        Assert.Contains("Status = 404", answer);
    }

    [Fact]
    public void An_Operation_Whose_Only_Answer_Is_An_Error_Status_Returns_A_Result()
    {
        // #241: a bare value is returned for a success only, so it would throw on every call.
        var client = Client.Value;

        Assert.Contains("Task<ResultsRemovedResult> RemovedAsync(", client.RestClients);
        Assert.Contains("public sealed record NotFound(global::Backend.Client.Contracts.ProblemDetails? Value) : ResultsRemovedResult(404);", client.RestClients);
        Assert.Contains("Task<ResultsRefusedResult> RefusedAsync(", client.RestClients);
        Assert.Contains("Task<PlainResultsRemovedResult> RemovedAsync(", client.RestClients);
        // No success arm, so nothing for EnsureSuccess() to return (#297).
        Assert.Null(client.Success("ResultsRemovedResult"));
        Assert.Null(client.Success("ResultsRefusedResult"));
    }

    [Theory]
    [InlineData("ResultsClient", "RemovedAsync", "GET /api/results/removed → NotFound { Value = ProblemDetails {")]
    [InlineData("ResultsClient", "RefusedAsync", "GET /api/results/refused → UnprocessableEntity { Value = ProblemDetails {")]
    [InlineData("PlainResultsClient", "RemovedAsync", "GET /plain/results/removed → NotFound { }")]
    // The value of an error class: the text, or the JSON as the server wrote it.
    [InlineData("ResultsClient", "BadAsync", "GET /api/results/bad → BadRequest { Value = x }")]
    [InlineData("ResultsClient", "TakenAsync", "GET /api/results/taken → Conflict { Value = {\"id\":6} }")]
    public async Task The_Client_Receives_The_Error_Status_That_Is_The_Only_Answer(string resource, string method, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ResultClasses);

        Assert.StartsWith(answer, await Client.Value.CallAsync(backend, resource, method));
    }
}
