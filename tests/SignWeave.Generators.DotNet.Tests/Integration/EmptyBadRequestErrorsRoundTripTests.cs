using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #345: with status code pages that write ProblemDetails, an empty 400 of the action arrives in
/// the arm of model validation as a problem without <c>errors</c>. The client has the member
/// nullable in <c>HttpValidationProblemDetails</c>, and so in <c>ValidationProblemDetails</c>,
/// which keeps deriving from it; against a hosted backend.
/// </summary>
public sealed class EmptyBadRequestErrorsRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(EmptyBadRequestBackends.Lanterns(EmptyBadRequestBackends.PagesWithProblemDetails), validationArm: true));

    private const string Errors = "global::System.Collections.Generic.IReadOnlyDictionary<string, string[]>";
    private const string Bases = "string? Type, string? Title, int? Status, string? Detail, string? Instance";
    private const string ErrorsName = "[property: global::System.Text.Json.Serialization.JsonPropertyName(\"errors\")] ";

    private static string Contracts(InlineDotNetClient client) => client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

    [Fact]
    public void The_Errors_Of_The_Validation_Problem_Are_Nullable_And_The_Arm_Stays()
    {
        var client = Client.Value;

        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors}? Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", Contracts(client), StringComparison.Ordinal);
        Assert.Contains($"public sealed record ValidationProblemDetails({Bases}, {Errors}? Errors) : HttpValidationProblemDetails(Type, Title, Status, Detail, Instance, Errors);", Contracts(client), StringComparison.Ordinal);
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? Value) : LanternsAddResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW2004" or "SW2029");
    }

    [Fact]
    public void Without_Status_Code_Pages_Nothing_Changes()
    {
        var client = InlineDotNetClient.Generate(EmptyBadRequestBackends.Lanterns(EmptyBadRequestBackends.Neither), validationArm: true);

        Assert.Contains($"public sealed record ValidationProblemDetails({Bases}, {Errors} Errors) : HttpValidationProblemDetails(Type, Title, Status, Detail, Instance, Errors);", Contracts(client), StringComparison.Ordinal);
        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors} Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", Contracts(client), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EmptyBadRequestBackends.PagesWithProblemDetails, "Bad Request")]
    [InlineData(EmptyBadRequestBackends.Neither, null)]
    public async Task The_Empty_400_Arrives_Without_Errors_And_Model_Validations_With_Them(string setup, string? emptyTitle)
    {
        var client = setup == EmptyBadRequestBackends.PagesWithProblemDetails ? Client.Value : InlineDotNetClient.Generate(EmptyBadRequestBackends.Lanterns(setup), validationArm: true);
        await using var backend = await InlineBackend.HostAsync(EmptyBadRequestBackends.Lanterns(setup));

        var (_, empty) = await client.ResultAsync(backend, "LanternsClient", "AddAsync", client.Create("Lantern", 1, "dim"));
        var (_, refused) = await client.ResultAsync(backend, "LanternsClient", "AddAsync", client.Create("Lantern", 1, null));

        Assert.Equal("BadRequest", empty!.GetType().Name);
        var problem = Member(empty, "Value");
        if (emptyTitle is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Equal(emptyTitle, Member(problem!, "Title"));
            Assert.Null(Member(problem!, "Errors"));
        }

        Assert.Equal("BadRequest", refused!.GetType().Name);
        var errors = (IReadOnlyDictionary<string, string[]>)Member(Member(refused, "Value")!, "Errors")!;
        Assert.Contains("Title", errors.Keys);
    }

    /// <summary>Code of a caller's own that treats MVC's validation problem as the other one.</summary>
    private const string Caller = """
        #nullable enable
        using Backend.Client.Contracts;

        public static class Caller
        {
            public static HttpValidationProblemDetails Assign(ValidationProblemDetails problem) => problem;

            public static bool IsHttp(ProblemDetails problem) => problem is HttpValidationProblemDetails;

            public static int Count(ValidationProblemDetails problem) => problem.Errors?.Count ?? 0;
        }
        """;

    [Fact]
    public void Code_That_Treats_The_One_As_The_Other_Compiles_And_Holds()
    {
        var assembly = Client.Value.CompileWith(Caller);
        var problem = Activator.CreateInstance(
            assembly.GetTypes().Single(t => t.Name == "ValidationProblemDetails"),
            null, "invalid", 400, null, null, null)!;
        var caller = assembly.GetType("Caller")!;

        Assert.Same(problem, caller.GetMethod("Assign")!.Invoke(null, [problem]));
        Assert.Equal(true, caller.GetMethod("IsHttp")!.Invoke(null, [problem]));
        Assert.Equal(0, caller.GetMethod("Count")!.Invoke(null, [problem]));
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
