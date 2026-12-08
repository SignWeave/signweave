using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #333: a result type of the backend's own that says its response through
/// <c>IEndpointMetadataProvider.PopulateMetadata</c>. Pins what ApiExplorer reports for it in
/// each position of a return type, and holds the generated client to a hosted backend.
/// </summary>
public sealed class OwnResultMetadataRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(OwnResultMetadataBackends.Kiosk, validationArm: true));

    private static string Responses(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(",", description.SupportedResponseTypes.OrderBy(r => r.StatusCode)
            .Select(r => $"{r.StatusCode}:{r.Type?.Name}[{string.Join(" ", r.ApiResponseFormats.Select(f => f.MediaType))}]"));

    [Fact]
    public async Task ApiExplorer_Lists_What_A_Type_Declares_Where_The_Return_Type_Names_It()
    {
        // ASP.NET Core calls PopulateMetadata for the declared return type, in a Task or a
        // ValueTask, and for every member of Results<…>; not behind IActionResult, and not for the
        // T of ActionResult<T>, which it takes as a value. Metadata without a type, and a
        // ProducesResponseTypeAttribute added as metadata, are not listed; typeof(void) is.
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        Assert.Equal(
            [
                "POST conventional 0:ProblemDetails[text/plain application/json text/json],200:Lantern[application/json],201:Void[],400:ProblemDetails[text/plain application/json text/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-action-result 200:TypedProblem`2[text/plain application/json text/json]",
                "POST lanterns/{id}/allot-annotated 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-bare 200:Lantern[application/json]",
                // An implementation in a generic base class, and a partial method.
                "POST lanterns/{id}/allot-base 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-iaction",
                "POST lanterns/{id}/allot-mvc 422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-mvc-task 422:ShortageProblem[application/problem+json]",
                // The members of a nested Results<…>.
                "POST lanterns/{id}/allot-nested 200:Lantern[application/json],404:Void[],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-ok 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-partial 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-plain 422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-task 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-task-plain 422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/allot-value-task 200:Lantern[application/json],422:ShortageProblem[application/problem+json]",
                "POST lanterns/{id}/clash 200:Lantern[application/json],204:Void[]",
                "POST lanterns/{id}/computed 200:Lantern[application/json],409:ShortageProblem[text/plain application/json text/json]",
                "POST lanterns/{id}/queue 200:Lantern[application/json],410:Void[]",
                "POST lanterns/{id}/queue-plain",
                "POST lanterns/{id}/retitle 200:Lantern[application/json],400:ProblemDetails[application/problem+json]",
                "POST lanterns/{id}/shortage 200:Lantern[application/json]",
                // An annotation of the controller for the same status: ApiExplorer lists its type only.
                "POST shelf/{id}/allot 200:Lantern[application/json],422:Refusal[text/plain application/json text/json]",
            ],
            backend.Describe(Responses));
    }

    [Fact]
    public void The_Arms_Are_Those_Of_The_Annotation_That_Says_The_Same()
    {
        var client = Client.Value;

        Assert.Contains("public sealed record UnprocessableEntity(global::Backend.Client.Contracts.ShortageProblem? Value) : LanternsAllotResult(422);", client.RestClients, StringComparison.Ordinal);
        // The action that also has the annotation (the report's workaround) has the same result.
        Assert.Equal(
            client.Result("LanternsAllotAnnotatedResult").Replace("LanternsAllotAnnotatedResult", "LanternsAllotResult", StringComparison.Ordinal),
            client.Result("LanternsAllotResult"));
        foreach (var name in new[] { "LanternsAllotTaskResult", "LanternsAllotValueTaskResult", "LanternsAllotOkResult" })
            Assert.Equal(client.Result(name).Replace(name, "LanternsAllotResult", StringComparison.Ordinal), client.Result("LanternsAllotResult"));
        Assert.Equal("Lantern", client.Success("LanternsAllotResult"));
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ProblemDetails? Value) : LanternsRetitleResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public enum ShortageKind", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Type_Whose_Response_Is_Not_Read_Is_Named_In_A_Warning()
    {
        var client = Client.Value;

        Assert.Equal(
            ["Lanterns.AllotBare", "Lanterns.Clash", "Lanterns.Compute", "Lanterns.Queue", "Lanterns.QueuePlain", "Lanterns.Shortage"],
            client.Diagnostics.Where(d => d.Code == "SW2027").Select(d => d.Subject).Order(StringComparer.Ordinal));
        // The plain return types keep SW2006, as for IActionResult with an annotation of an error status.
        Assert.Equal(
            ["Lanterns.AllotIAction", "Lanterns.AllotMvc", "Lanterns.AllotMvcTask", "Lanterns.AllotPlain", "Lanterns.AllotTaskPlain", "Lanterns.QueuePlain"],
            client.Diagnostics.Where(d => d.Code == "SW2006").Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_422_Arrives_In_Its_Arm()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        var (_, shortage) = await client.ResultAsync(backend, "LanternsClient", "AllotAsync", 1, client.Create("AllotRequest", 9));
        var (_, allotted) = await client.ResultAsync(backend, "LanternsClient", "AllotAsync", 1, client.Create("AllotRequest", 1));

        Assert.Equal("UnprocessableEntity", shortage!.GetType().Name);
        var problem = shortage.GetType().GetProperty("Value")!.GetValue(shortage)!;
        Assert.Equal("Gone", problem.GetType().GetProperty("Shortfall")!.GetValue(problem)!.ToString());
        Assert.Equal("Too few", problem.GetType().GetProperty("Detail")!.GetValue(problem));
        Assert.Equal("Ok", allotted!.GetType().Name);
    }

    [Fact]
    public void A_Base_Class_Implementation_And_A_Partial_Method_Give_The_Arms_Of_The_Issue_s_Type()
    {
        var client = Client.Value;

        foreach (var name in new[] { "LanternsAllotBaseResult", "LanternsAllotPartialResult" })
            Assert.Equal(client.Result(name).Replace(name, "LanternsAllotResult", StringComparison.Ordinal), client.Result("LanternsAllotResult"));
    }

    [Fact]
    public async Task The_Members_Of_A_Nested_Results_Arrive_In_Their_Arms()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        var (_, shortage) = await client.ResultAsync(backend, "LanternsClient", "AllotNestedAsync", 1, client.Create("AllotRequest", 9));
        var (_, allotted) = await client.ResultAsync(backend, "LanternsClient", "AllotNestedAsync", 1, client.Create("AllotRequest", 1));
        var (_, missing) = await client.ResultAsync(backend, "LanternsClient", "AllotNestedAsync", 0, client.Create("AllotRequest", 1));

        Assert.Equal("UnprocessableEntity", shortage!.GetType().Name);
        var problem = shortage.GetType().GetProperty("Value")!.GetValue(shortage)!;
        Assert.Equal("Gone", problem.GetType().GetProperty("Shortfall")!.GetValue(problem)!.ToString());
        Assert.Equal("Ok", allotted!.GetType().Name);
        Assert.Equal("NotFound", missing!.GetType().Name);
        Assert.DoesNotContain(client.Diagnostics, d => d.Subject == "Lanterns.AllotNested");
    }

    [Fact]
    public async Task An_Annotation_Of_The_Controller_For_The_Same_Status_Stays_Next_To_The_Type_s_Body()
    {
        // ApiExplorer lists the annotation's type only; the server writes the type's body, and a
        // filter may write the annotation's: the arm has both (#333, review), as for an annotation
        // of the action.
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        Assert.Contains(
            "public sealed record UnprocessableEntity(global::Backend.Client.Contracts.ShortageProblem? ShortageProblem = null, global::Backend.Client.Contracts.Refusal? Refusal = null) : ShelfAllotResult(422);",
            client.RestClients,
            StringComparison.Ordinal);
        var (_, shortage) = await client.ResultAsync(backend, "ShelfClient", "AllotAsync", 1, client.Create("AllotRequest", 9));

        Assert.Equal("UnprocessableEntity", shortage!.GetType().Name);
        var problem = shortage.GetType().GetProperty("ShortageProblem")!.GetValue(shortage)!;
        Assert.Equal("Gone", problem.GetType().GetProperty("Shortfall")!.GetValue(problem)!.ToString());
        Assert.Null(shortage.GetType().GetProperty("Refusal")!.GetValue(shortage));
    }

    [Fact]
    public async Task The_400_Of_The_Type_And_The_400_Of_Model_Validation_Are_Both_The_ProblemDetails_Arm()
    {
        // The server answers the type's 400 with a ProblemDetails, and a request model validation
        // refuses with a ValidationProblemDetails; the arm's ProblemDetails, the base of both, reads both (#358).
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(OwnResultMetadataBackends.Kiosk);

        var (_, own) = await client.ResultAsync(backend, "LanternsClient", "RetitleAsync", 1, client.Create("LanternDraft", ""));
        var (_, refused) = await client.ResultAsync(backend, "LanternsClient", "RetitleAsync", 1, client.Create("LanternDraft", new object?[] { null }));

        Assert.Equal("BadRequest", own!.GetType().Name);
        var ownProblem = own.GetType().GetProperty("Value")!.GetValue(own)!;
        Assert.Equal("No name", ownProblem.GetType().GetProperty("Detail")!.GetValue(ownProblem));
        Assert.Equal("BadRequest", refused!.GetType().Name);
        var validation = refused.GetType().GetProperty("Value")!.GetValue(refused)!;
        Assert.Equal("One or more validation errors occurred.", validation.GetType().GetProperty("Title")!.GetValue(validation));
    }
}
