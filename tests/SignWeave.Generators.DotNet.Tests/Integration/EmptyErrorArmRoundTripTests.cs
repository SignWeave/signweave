using System.Text.Json;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #334: an action that answers one error status empty and with a body something else types.
/// Pins what a hosted backend writes for both in the four set-ups of status code pages and
/// <c>AddProblemDetails()</c>, and holds the generated client to it: with both calls the arm has
/// the pages' <c>ProblemDetails</c> next to the typed body.
/// </summary>
public sealed class EmptyErrorArmRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails)));

    private const string Contracts = "global::Backend.Client.Contracts.";

    [Theory]
    [InlineData(EmptyErrorArmBackends.PagesWithProblemDetails, "401 application/problem+json title", "404 application/problem+json title")]
    [InlineData(EmptyErrorArmBackends.PagesOnly, "401 text/plain Status Code: 401; Unauthorized", "404 text/plain Status Code: 404; Not Found")]
    [InlineData(EmptyErrorArmBackends.ProblemDetailsOnly, "401  ", "404  ")]
    [InlineData(EmptyErrorArmBackends.Neither, "401  ", "404  ")]
    public async Task Only_Status_Code_Pages_With_ProblemDetails_Fill_The_Empty_Answer_And_The_Typed_One_Arrives_As_It_Is(string setup, string empty401, string empty404)
    {
        await using var backend = await InlineBackend.HostAsync(EmptyErrorArmBackends.Kiosk(setup));

        Assert.Equal(empty401, await AnswerAsync(backend, HttpMethod.Post, "lanterns/0/unlock-json"));
        Assert.Equal(empty404, await AnswerAsync(backend, HttpMethod.Get, "lanterns/0"));
        Assert.Equal("401 application/json {\"flavor\":\"sour\",\"reason\":\"No key\"}", await AnswerAsync(backend, HttpMethod.Post, "lanterns/1/unlock-json"));
        Assert.Equal("404 application/json {\"flavor\":\"sour\",\"reason\":\"No key\"}", await AnswerAsync(backend, HttpMethod.Get, "lanterns/1"));
        // The issue's action writes its body with the content type of the pages' problem.
        Assert.Equal("401 application/problem+json {\"flavor\":\"sour\",\"reason\":\"No key\"}", await AnswerAsync(backend, HttpMethod.Post, "lanterns/1/unlock"));
        Assert.Equal("401 application/problem+json {\"flavor\":\"sour\",\"reason\":\"No key\"}", await AnswerAsync(backend, HttpMethod.Post, "ledger/1/sneak"));
        // Both answers as members of the return type.
        Assert.Equal(empty404, await AnswerAsync(backend, HttpMethod.Get, "ledger/0"));
        Assert.Equal("404 application/json {\"flavor\":\"sour\",\"reason\":\"No key\"}", await AnswerAsync(backend, HttpMethod.Get, "ledger/1"));
        Assert.Equal(empty401.Replace("401", "400", StringComparison.Ordinal).Replace("Unauthorized", "Bad Request", StringComparison.Ordinal), await AnswerAsync(backend, HttpMethod.Post, "ledger/0/check"));
        Assert.Equal("400 application/problem+json title", await AnswerAsync(backend, HttpMethod.Post, "ledger/1/check"));
    }

    /// <summary>The status, the media type and the body; for a problem only that it has a <c>title</c>.</summary>
    private static async Task<string> AnswerAsync(InlineBackend backend, HttpMethod method, string path)
    {
        using var response = await backend.Http.SendAsync(new HttpRequestMessage(method, path));
        var body = (await response.Content.ReadAsStringAsync()).Trim();
        if (body.Contains("\"title\"", StringComparison.Ordinal) && !body.Contains("flavor", StringComparison.Ordinal))
            body = "title";
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {body}";
    }

    [Fact]
    public void The_Arm_Has_The_ProblemDetails_Next_To_The_Typed_Body()
    {
        var client = Client.Value;

        var both = $"({Contracts}ProblemDetails? ProblemDetails = null, {Contracts}DenialProblem? DenialProblem = null)";
        Assert.Contains($"public sealed record Unauthorized{both} : LanternsUnlockJsonResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record NotFound{both} : LanternsGetResult(404);", client.RestClients, StringComparison.Ordinal);
        // A controller's annotation, an API convention and a result type of the backend's own alike.
        Assert.Contains($"public sealed record NotFound{both} : ShelfGetResult(404);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record NotFound{both} : VaultFindLanternResult(404);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized{both} : LanternsPassResult(401);", client.RestClients, StringComparison.Ordinal);
        // Not told apart: a ProblemDetails of the backend's own, and a body written as problem JSON.
        Assert.Contains("public sealed record Unauthorized(global::System.Text.Json.JsonElement? Value) : LanternsRefuseResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Unauthorized(global::System.Text.Json.JsonElement? Value) : LanternsUnlockResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal(["Lanterns.Refuse", "Lanterns.Unlock", "Ledger.Sneak"], client.Diagnostics.Where(d => d.Code == "SW2004").Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Both_Answers_As_Members_Of_The_Return_Type_Give_The_Same_Arm()
    {
        var client = Client.Value;

        Assert.Contains($"public sealed record NotFound({Contracts}ProblemDetails? ProblemDetails = null, {Contracts}DenialProblem? DenialProblem = null) : LedgerGetResult(404);", client.RestClients, StringComparison.Ordinal);
        // The pages' problem and the validation problem, which arrives without its errors under
        // AddProblemDetails() (#343): the validation problem, whose errors are optional, is both.
        Assert.Contains($"public sealed record BadRequest({Contracts}HttpValidationProblemDetails? Value) : LedgerCheckResult(400);", client.RestClients, StringComparison.Ordinal);
        // A return statement that writes the annotated body as problem JSON: not told apart.
        Assert.Contains("public sealed record Unauthorized(global::System.Text.Json.JsonElement? Value) : LedgerSneakResult(401);", client.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Empty_BadRequest_And_The_ValidationProblem_Arrive_As_The_ValidationProblem()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails));

        var (_, filled) = await client.ResultAsync(backend, "LedgerClient", "CheckAsync", 0);
        var (_, validation) = await client.ResultAsync(backend, "LedgerClient", "CheckAsync", 1);

        var problem = Member(filled!, "Value")!;
        Assert.Equal("Bad Request", Member(problem, "Title"));
        Assert.Null(Member(problem, "Errors"));
        // Measured: under AddProblemDetails() this backend writes the validation problem without
        // its errors (#343), so only the title tells the two apart here.
        var validationProblem = Member(validation!, "Value")!;
        Assert.Equal("One or more validation errors occurred.", Member(validationProblem, "Title"));
        Assert.Null(Member(validationProblem, "Errors"));
    }

    [Theory]
    [InlineData(EmptyErrorArmBackends.PagesOnly)]
    [InlineData(EmptyErrorArmBackends.ProblemDetailsOnly)]
    [InlineData(EmptyErrorArmBackends.Neither)]
    public void Without_Status_Code_Pages_That_Write_ProblemDetails_The_Arm_Is_The_Typed_Body_Optional(string setup)
    {
        var client = InlineDotNetClient.Generate(EmptyErrorArmBackends.Kiosk(setup));

        var denial = $"({Contracts}DenialProblem? Value)";
        Assert.Contains($"public sealed record Unauthorized{denial} : LanternsUnlockResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized{denial} : LanternsUnlockJsonResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record NotFound{denial} : LanternsGetResult(404);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized({Contracts}RefusalProblem? Value) : LanternsRefuseResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record NotFound() : LanternsSeekResult(404);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record NotFound{denial} : LedgerGetResult(404);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains($"public sealed record Unauthorized{denial} : LedgerSneakResult(401);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
    }

    [Fact]
    public void A_Global_Declaration_Of_The_Same_Body_Gives_The_Same_Arms()
    {
        // The docs' table for a global body: an empty answer under status code pages has their
        // ProblemDetails and the global body. An annotation of the action says the same.
        var global = InlineDotNetClient.Generate(
            EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails),
            ConfigLoader.Parse("responses:\n  global:\n    - type: Kiosk.DenialProblem\n      statuses: [404]\n"));

        foreach (var result in new[] { "LanternsGetResult", "ShelfGetResult", "VaultFindLanternResult", "LedgerGetResult" })
            Assert.Equal(Client.Value.Result(result), global.Result(result));
        Assert.Equal(
            global.Result("LanternsSeekResult").Replace("LanternsSeekResult", "LanternsGetResult", StringComparison.Ordinal),
            global.Result("LanternsGetResult"));
    }

    [Theory]
    [InlineData("LanternsClient", "UnlockJsonAsync", "Unauthorized")]
    [InlineData("LanternsClient", "GetAsync", "NotFound")]
    [InlineData("ShelfClient", "GetAsync", "NotFound")]
    [InlineData("VaultClient", "FindLanternAsync", "NotFound")]
    [InlineData("LanternsClient", "PassAsync", "Unauthorized")]
    [InlineData("LedgerClient", "GetAsync", "NotFound")]
    public async Task Each_Answer_Arrives_In_Its_Form(string clientName, string method, string arm)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails));

        var (_, filled) = await client.ResultAsync(backend, clientName, method, 0);
        var (_, typed) = await client.ResultAsync(backend, clientName, method, 1);

        Assert.Equal(arm, filled!.GetType().Name);
        var problem = Member(filled, "ProblemDetails")!;
        Assert.Equal(arm == "NotFound" ? "Not Found" : "Unauthorized", Member(problem, "Title"));
        Assert.Null(Member(filled, "DenialProblem"));
        Assert.Equal(arm, typed!.GetType().Name);
        Assert.Null(Member(typed, "ProblemDetails"));
        Assert.Equal("sour", Member(Member(typed, "DenialProblem")!, "Flavor"));
    }

    [Theory]
    [InlineData("LanternsClient", "RefuseAsync", "bitter")]
    [InlineData("LanternsClient", "UnlockAsync", "sour")]
    [InlineData("LedgerClient", "SneakAsync", "sour")]
    public async Task Bodies_Nothing_Tells_Apart_Arrive_As_Json(string clientName, string method, string flavor)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(EmptyErrorArmBackends.Kiosk(EmptyErrorArmBackends.PagesWithProblemDetails));

        var (_, filled) = await client.ResultAsync(backend, clientName, method, 0);
        var (_, typed) = await client.ResultAsync(backend, clientName, method, 1);

        Assert.Equal("Unauthorized", ((JsonElement)Member(filled!, "Value")!).GetProperty("title").GetString());
        Assert.Equal(flavor, ((JsonElement)Member(typed!, "Value")!).GetProperty("flavor").GetString());
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
