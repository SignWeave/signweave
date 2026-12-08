using System.Text.Json;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #358: a 400 arm with the framework's plain <c>ProblemDetails</c> and a validation problem.
/// Without <c>responses.problemDiscriminator</c> the arm is read as <c>ProblemDetails</c>, the
/// base of both, whose extension data holds the <c>errors</c>; with it, and a backend that writes
/// the member, the arm has one member per form; against a hosted backend.
/// </summary>
public sealed class ProblemPairRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Untold = new(() => InlineDotNetClient.Generate(ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: false), validationArm: true));

    private static readonly Lazy<InlineDotNetClient> Told = new(() => InlineDotNetClient.Generate(
        ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: true), ConfigLoader.Parse(ProblemPairBackends.DiscriminatorConfig), validationArm: true));

    private const string Problem = "global::Backend.Client.Contracts.ProblemDetails";

    [Fact]
    public void Without_A_Discriminator_The_Arm_Is_ProblemDetails_And_The_Pair_Is_Named_Once()
    {
        var client = Untold.Value;

        Assert.Contains($"public sealed record BadRequest({Problem}? Value) : SignalsRenameResult(400);", client.RestClients, StringComparison.Ordinal);
        // The arm that was a JsonElement (SW2004) is the base type as well.
        Assert.Contains($"public sealed record BadRequest({Problem}? Value) : SignalsCheckResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("<param name=\"Value\">A <c>ProblemDetails</c> or a <c>ValidationProblemDetails</c>, which nothing in the response tells apart (SW2038)", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("<param name=\"Value\">A <c>ProblemDetails</c> or a <c>HttpValidationProblemDetails</c>, which nothing in the response tells apart (SW2038)", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain("JsonElement? Value) : SignalsCheckResult", client.RestClients, StringComparison.Ordinal);
        var warning = Assert.Single(client.Diagnostics, d => d.Code == "SW2038");
        Assert.Contains("2 operations answer", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task Without_A_Discriminator_Both_Answers_Arrive_As_ProblemDetails(string setup)
    {
        var client = Untold.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(setup, discriminator: false));

        var (_, refused) = await client.ResultAsync(backend, "SignalsClient", "RenameAsync", 1, client.Create("SignalDraft", new object?[] { null }));
        var (_, reserved) = await client.ResultAsync(backend, "SignalsClient", "RenameAsync", 0, client.Create("SignalDraft", "Beacon"));

        Assert.Equal("BadRequest", refused!.GetType().Name);
        var validation = Member(refused, "Value")!;
        Assert.Equal("ProblemDetails", validation.GetType().Name);
        Assert.Equal("One or more validation errors occurred.", Member(validation, "Title"));
        // Where the errors are: the extension data of ProblemDetails.
        var extensions = (Dictionary<string, JsonElement>)Member(validation, "Extensions")!;
        Assert.True(extensions["errors"].TryGetProperty("Name", out _));

        Assert.Equal("BadRequest", reserved!.GetType().Name);
        var plain = Member(reserved, "Value")!;
        Assert.Equal("Signal 0 is reserved", Member(plain, "Title"));
        Assert.False(((Dictionary<string, JsonElement>?)Member(plain, "Extensions"))?.ContainsKey("errors") ?? false);
    }

    [Fact]
    public void With_A_Discriminator_The_Arm_Has_A_Member_Per_Form()
    {
        var client = Told.Value;

        Assert.Contains(
            "public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? ValidationProblemDetails = null, " + Problem + "? ProblemDetails = null) : SignalsRenameResult(400);",
            client.RestClients, StringComparison.Ordinal);
        Assert.Contains(
            "public sealed record BadRequest(global::Backend.Client.Contracts.HttpValidationProblemDetails? HttpValidationProblemDetails = null, " + Problem + "? ProblemDetails = null) : SignalsCheckResult(400);",
            client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW2038" or "SW2004");
        // The modifier is not read (ADR 0042): SW1004 says so for each of the two options, and
        // the key says what it does for the problems.
        Assert.Equal(2, client.Diagnostics.Count(d => d.Code == "SW1004" && d.Subject == "serialization.rest" && d.Message.Contains("WithAddedModifier(ProblemKinds.Write)", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task With_A_Discriminator_Each_Answer_Arrives_As_Its_Kind(string setup)
    {
        var client = Told.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(setup, discriminator: true));

        var (_, refused) = await client.ResultAsync(backend, "SignalsClient", "RenameAsync", 1, client.Create("SignalDraft", new object?[] { null }));
        var (_, reserved) = await client.ResultAsync(backend, "SignalsClient", "RenameAsync", 0, client.Create("SignalDraft", "Beacon"));
        var (_, taken) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync", client.Create("SignalDraft", "taken"));
        var (_, checkReserved) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync", client.Create("SignalDraft", new object?[] { null }));

        // Model validation's 400: the validation kind, with its errors.
        Assert.Null(Member(refused!, "ProblemDetails"));
        var errors = (IReadOnlyDictionary<string, string[]>)Member(Member(refused!, "ValidationProblemDetails")!, "Errors")!;
        Assert.Contains("Name", errors.Keys);
        // The middleware's plain problem: the problem kind.
        Assert.Null(Member(reserved!, "ValidationProblemDetails"));
        Assert.Equal("Signal 0 is reserved", Member(Member(reserved!, "ProblemDetails")!, "Title"));
        // The action's validation problem through the problem writer, and model validation's in the same arm.
        Assert.Contains("name", ((IReadOnlyDictionary<string, string[]>)Member(Member(taken!, "HttpValidationProblemDetails")!, "Errors")!).Keys);
        Assert.NotNull(Member(checkReserved!, "HttpValidationProblemDetails"));
    }

    [Fact]
    public async Task An_Answer_Without_The_Member_Is_None_Of_The_Forms_And_Arrives_In_The_Catch_All_Arm()
    {
        // The key is declared, the backend does not write the member: neither form's test passes.
        var client = Told.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemPairBackends.Kiosk(ProblemPairBackends.Without, discriminator: false));

        var (_, refused) = await client.ResultAsync(backend, "SignalsClient", "RenameAsync", 1, client.Create("SignalDraft", new object?[] { null }));

        Assert.Equal("Unexpected", refused!.GetType().Name);
        Assert.Equal(400, Member(refused, "Status"));
        Assert.Equal(JsonValueKind.Object, ((JsonElement?)Member(refused, "Json"))!.Value.ValueKind);
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
