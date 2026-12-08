using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #351: a <c>BadRequest()</c> of MVC that an <c>ActionResult&lt;T&gt;</c> action answers arrives
/// in the arm of model validation as a problem without <c>errors</c>, written by MVC's client
/// error mapping in every set-up; so does <c>Problem(statusCode: 400)</c>, in an arm an annotation types as <c>ValidationProblemDetails</c>. The client has the member nullable in
/// <c>HttpValidationProblemDetails</c>, and so in <c>ValidationProblemDetails</c>, which keeps
/// deriving from it; against a hosted backend.
/// </summary>
public sealed class MvcBadRequestErrorsRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(MvcBadRequestBackends.Lanterns(MvcBadRequestBackends.Neither), validationArm: true));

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

    [Theory]
    [InlineData(MvcBadRequestBackends.Neither)]
    [InlineData(MvcBadRequestBackends.PagesWithProblemDetails)]
    public async Task The_BadRequest_Arrives_Without_Errors_And_Model_Validations_With_Them(string setup)
    {
        // The generated output does not depend on the set-up: the client error mapping writes it.
        var client = setup == MvcBadRequestBackends.Neither ? Client.Value : InlineDotNetClient.Generate(MvcBadRequestBackends.Lanterns(setup), validationArm: true);
        Assert.Equal(Contracts(Client.Value), Contracts(client));
        await using var backend = await InlineBackend.HostAsync(MvcBadRequestBackends.Lanterns(setup));

        var (_, taken) = await client.ResultAsync(backend, "LanternsClient", "AddAsync", client.Create("Lantern", 1, "taken"));
        var (_, refused) = await client.ResultAsync(backend, "LanternsClient", "AddAsync", client.Create("Lantern", 1, null));

        Assert.Equal("BadRequest", taken!.GetType().Name);
        var problem = Member(taken, "Value")!;
        Assert.Equal("Bad Request", Member(problem, "Title"));
        Assert.Null(Member(problem, "Errors"));

        Assert.Equal("BadRequest", refused!.GetType().Name);
        var errors = (IReadOnlyDictionary<string, string[]>)Member(Member(refused, "Value")!, "Errors")!;
        Assert.Contains("Title", errors.Keys);
    }

    [Fact]
    public async Task With_The_Mapping_Suppressed_The_Empty_400_Arrives_Without_A_Value()
    {
        // SuppressMapClientErrors is not read: the arm is the same. Its value is nullable in .NET,
        // and the empty answer arrives in it without one.
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(MvcBadRequestBackends.Lanterns(MvcBadRequestBackends.MappingSuppressed));

        var (_, taken) = await client.ResultAsync(backend, "LanternsClient", "AddAsync", client.Create("Lantern", 1, "taken"));

        Assert.Equal("BadRequest", taken!.GetType().Name);
        Assert.Null(Member(taken, "Value"));
    }

    [Fact]
    public async Task The_Problem_Of_The_Action_Arrives_In_The_Annotated_Arm_Without_Errors()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(MvcBadRequestBackends.Lanterns(MvcBadRequestBackends.Neither));

        var (_, taken) = await client.ResultAsync(backend, "LanternsClient", "CheckAsync", client.Create("Lantern", 1, "taken"));
        var (_, refused) = await client.ResultAsync(backend, "LanternsClient", "CheckAsync", client.Create("Lantern", 1, null));

        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? Value) : LanternsCheckResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("BadRequest", taken!.GetType().Name);
        Assert.Equal("Taken", Member(Member(taken, "Value")!, "Title"));
        Assert.Null(Member(Member(taken, "Value")!, "Errors"));
        Assert.Equal("BadRequest", refused!.GetType().Name);
        Assert.NotNull(Member(Member(refused, "Value")!, "Errors"));
    }

    [Theory]
    // Each action makes the member optional on its own.
    [InlineData("return BadRequest();", "return NotFound();")]
    [InlineData("return Problem(statusCode: 400, title: \"Taken\");", "return Problem(statusCode: 409, title: \"Taken\");")]
    public void Each_Action_Makes_The_Errors_Nullable_On_Its_Own(string answer, string instead)
    {
        var client = InlineDotNetClient.Generate(MvcBadRequestBackends.Lanterns(MvcBadRequestBackends.Neither).Replace(answer, instead, StringComparison.Ordinal), validationArm: true);

        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors}? Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", Contracts(client), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Such_An_Action_Nothing_Changes()
    {
        var client = InlineDotNetClient.Generate(MvcBadRequestBackends.WithoutThem(MvcBadRequestBackends.Neither), validationArm: true);

        Assert.Contains($"public sealed record ValidationProblemDetails({Bases}, {Errors} Errors) : HttpValidationProblemDetails(Type, Title, Status, Detail, Instance, Errors);", Contracts(client), StringComparison.Ordinal);
        Assert.Contains($"public record HttpValidationProblemDetails({Bases}, {ErrorsName}{Errors} Errors) : ProblemDetails(Type, Title, Status, Detail, Instance);", Contracts(client), StringComparison.Ordinal);
    }

    /// <summary>Code of a caller's own that treats MVC's validation problem as the other one.</summary>
    private const string Caller = """
        #nullable enable
        using Backend.Client.Contracts;

        public static class Caller
        {
            public static HttpValidationProblemDetails Assign(ValidationProblemDetails problem) => problem;

            public static int Count(ValidationProblemDetails problem) => problem.Errors?.Count ?? 0;
        }
        """;

    [Fact]
    public void Code_That_Checks_The_Errors_Compiles_And_Holds()
    {
        var assembly = Client.Value.CompileWith(Caller);
        var problem = Activator.CreateInstance(
            assembly.GetTypes().Single(t => t.Name == "ValidationProblemDetails"),
            null, "Bad Request", 400, null, null, null)!;
        var caller = assembly.GetType("Caller")!;

        Assert.Same(problem, caller.GetMethod("Assign")!.Invoke(null, [problem]));
        Assert.Equal(0, caller.GetMethod("Count")!.Invoke(null, [problem]));
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
