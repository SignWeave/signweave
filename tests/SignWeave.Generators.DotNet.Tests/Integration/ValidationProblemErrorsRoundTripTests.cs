using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #343: under <c>AddProblemDetails()</c> the typed validation problem of a controller action
/// arrives without <c>errors</c>. The client has the member nullable in
/// <c>HttpValidationProblemDetails</c>, and so in MVC's <c>ValidationProblemDetails</c>, which
/// keeps deriving from it; against a hosted backend.
/// </summary>
public sealed class ValidationProblemErrorsRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(ValidationProblemBackends.Lanterns(ValidationProblemBackends.ProblemDetails), validationArm: true));

    private static readonly Lazy<InlineDotNetClient> WithPages = new(() => InlineDotNetClient.Generate(ValidationProblemBackends.Lanterns(ValidationProblemBackends.PagesWithProblemDetails), validationArm: true));

    private const string Errors = "global::System.Collections.Generic.IReadOnlyDictionary<string, string[]>";
    private const string Bases = "string? Type, string? Title, int? Status, string? Detail, string? Instance";
    private const string ErrorsName = "[property: global::System.Text.Json.Serialization.JsonPropertyName(\"errors\")] ";

    private static string Contracts(InlineDotNetClient client) => client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

    [Fact]
    public void The_Errors_Are_Nullable_In_Both_Types_And_The_Hierarchy_Stays()
    {
        var contracts = Contracts(Client.Value);

        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors}? Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public sealed record ValidationProblemDetails({Bases}, {Errors}? Errors) : HttpValidationProblemDetails(Type, Title, Status, Detail, Instance, Errors);", contracts, StringComparison.Ordinal);
        Assert.Equal(["Lanterns.Check", "Lanterns.Mark", "Plain.Check"], Client.Value.Diagnostics.Where(d => d.Code == "SW2029").Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Without_AddProblemDetails_Nothing_Changes()
    {
        var client = InlineDotNetClient.Generate(ValidationProblemBackends.Lanterns(ValidationProblemBackends.Without), validationArm: true);
        var contracts = Contracts(client);

        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors} Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public sealed record ValidationProblemDetails({Bases}, {Errors} Errors) : HttpValidationProblemDetails(Type, Title, Status, Detail, Instance, Errors);", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2029");
    }

    /// <summary>Code of a caller's own that treats MVC's validation problem as the other one.</summary>
    private const string Caller = """
        #nullable enable
        using Backend.Client.Contracts;

        public static class Caller
        {
            public static HttpValidationProblemDetails Assign(ValidationProblemDetails problem) => problem;

            public static bool IsHttp(ProblemDetails problem) => problem is HttpValidationProblemDetails;

            public static int Count(HttpValidationProblemDetails problem) => problem.Errors?.Count ?? 0;
        }
        """;

    [Theory]
    [InlineData(ValidationProblemBackends.ProblemDetails)]
    [InlineData(ValidationProblemBackends.Without)]
    public void Code_That_Treats_The_One_As_The_Other_Compiles_And_Holds(string setup)
    {
        var client = setup == ValidationProblemBackends.ProblemDetails ? Client.Value : InlineDotNetClient.Generate(ValidationProblemBackends.Lanterns(setup), validationArm: true);
        var assembly = client.CompileWith(Caller);
        var problem = Activator.CreateInstance(
            assembly.GetTypes().Single(t => t.Name == "ValidationProblemDetails"),
            null, "invalid", 400, null, null, new Dictionary<string, string[]> { ["title"] = ["too long"] })!;
        var caller = assembly.GetType("Caller")!;

        Assert.Same(problem, caller.GetMethod("Assign")!.Invoke(null, [problem]));
        Assert.Equal(true, caller.GetMethod("IsHttp")!.Invoke(null, [problem]));
        Assert.Equal(1, caller.GetMethod("Count")!.Invoke(null, [problem]));
    }

    [Theory]
    [InlineData(ValidationProblemBackends.ProblemDetails, false)]
    [InlineData(ValidationProblemBackends.Without, true)]
    public async Task The_Typed_Validation_Problem_Arrives_With_Its_Errors_Only_Without_AddProblemDetails(string setup, bool withErrors)
    {
        var client = setup == ValidationProblemBackends.ProblemDetails ? Client.Value : InlineDotNetClient.Generate(ValidationProblemBackends.Lanterns(setup), validationArm: true);
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(setup));

        var (_, result) = await client.ResultAsync(backend, "LanternsClient", "CheckAsync", 0);

        Assert.Equal("BadRequest", result!.GetType().Name);
        var problem = Member(result, "Value")!;
        Assert.Equal("One or more validation errors occurred.", Member(problem, "Title"));
        var errors = (IReadOnlyDictionary<string, string[]>?)Member(problem, "Errors");
        if (withErrors)
            Assert.Equal(["too long"], errors!["title"]);
        else
            Assert.Null(errors);
    }

    [Fact]
    public async Task The_Validation_Problem_Of_Model_Validation_Arrives_With_Its_Errors()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(ValidationProblemBackends.ProblemDetails));

        var (_, result) = await client.ResultAsync(backend, "LanternsClient", "RelightAsync", client.Create("Lantern", 1, null));

        Assert.Equal("BadRequest", result!.GetType().Name);
        var errors = (IReadOnlyDictionary<string, string[]>)Member(Member(result, "Value")!, "Errors")!;
        Assert.Contains("Title", errors.Keys);
    }

    [Fact]
    public async Task Without_ApiController_The_Typed_Validation_Problem_Arrives_Without_A_Body()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(ValidationProblemBackends.ProblemDetails));

        var (_, result) = await client.ResultAsync(backend, "PlainClient", "CheckAsync", 0);

        Assert.Equal("BadRequest", result!.GetType().Name);
        Assert.Null(Member(result, "Value"));
    }

    [Fact]
    public async Task Next_To_An_Empty_BadRequest_Both_Answers_Arrive_As_The_Typed_Validation_Problem()
    {
        // With status code pages (#334) the empty 400 is filled with a problem without errors;
        // the arm is the typed validation problem alone, whose errors are optional.
        var client = WithPages.Value;
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lanterns(ValidationProblemBackends.PagesWithProblemDetails));

        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.HttpValidationProblemDetails? Value) : LanternsMarkResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
        var titles = new List<string?>();
        foreach (var id in new[] { 0, 1 })
        {
            var (_, result) = await client.ResultAsync(backend, "LanternsClient", "MarkAsync", id);
            Assert.Equal("BadRequest", result!.GetType().Name);
            var problem = Member(result, "Value")!;
            Assert.Null(Member(problem, "Errors"));
            titles.Add((string?)Member(problem, "Title"));
        }
        Assert.Equal(["One or more validation errors occurred.", "Bad Request"], titles);
    }

    [Theory]
    [InlineData(ValidationProblemBackends.ProblemDetails)]
    [InlineData(ValidationProblemBackends.Without)]
    public async Task Next_To_Another_Body_Each_Answer_Arrives_In_Its_Own_Member(string setup)
    {
        // The validation problem the action writes as its value has its errors in every set-up,
        // and they tell it apart from the lamp; the typed validation problem is told apart by its
        // content type under AddProblemDetails(), by its errors without.
        var client = InlineDotNetClient.Generate(ValidationProblemBackends.Lamps(setup), validationArm: true);
        await using var backend = await InlineBackend.HostAsync(ValidationProblemBackends.Lamps(setup));
        var under = setup == ValidationProblemBackends.ProblemDetails;

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
        foreach (var operation in new[] { "Bad", "Check" })
        {
            Assert.Contains($"public sealed record BadRequest(global::Backend.Client.Contracts.HttpValidationProblemDetails? HttpValidationProblemDetails = null, global::Backend.Client.Contracts.Lamp? Lamp = null) : Lamps{operation}Result(400);", client.RestClients, StringComparison.Ordinal);

            var (_, problem) = await client.ResultAsync(backend, "LampsClient", operation + "Async", 0);
            Assert.Equal("BadRequest", problem!.GetType().Name);
            Assert.Null(Member(problem, "Lamp"));
            var errors = (IReadOnlyDictionary<string, string[]>?)Member(Member(problem, "HttpValidationProblemDetails")!, "Errors");
            if (operation == "Check" && under)
                Assert.Null(errors);
            else
                Assert.Equal(["too dark"], errors!["shade"]);

            var (_, lamp) = await client.ResultAsync(backend, "LampsClient", operation + "Async", 1);
            Assert.Equal("BadRequest", lamp!.GetType().Name);
            Assert.Null(Member(lamp, "HttpValidationProblemDetails"));
            Assert.Equal("amber", Member(Member(lamp, "Lamp")!, "Shade"));
        }
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
