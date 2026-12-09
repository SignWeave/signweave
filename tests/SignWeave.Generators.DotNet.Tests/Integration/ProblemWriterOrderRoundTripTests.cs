using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #368: where <c>Startup.Configure</c> calls <c>AddProblemDetails()</c> before
/// <c>AddControllers()</c>, the members and errors that a controller action hands to the problem
/// writer arrive, and the client has them as declared; after it, as before #368. A polymorphic
/// problem lacks its discriminator in either order. Each client against its own hosted backend.
/// </summary>
public sealed class ProblemWriterOrderRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> BeforeClient = new(() => InlineDotNetClient.Generate(ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Before)));

    private static readonly Lazy<InlineDotNetClient> AfterClient = new(() => InlineDotNetClient.Generate(ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.After)));

    private const string Bases = "string? Type, string? Title, int? Status, string? Detail, string? Instance";

    private const string LeftOut = "[property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]";

    private static string Contracts(InlineDotNetClient client) => client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

    private static IEnumerable<string> Warned(InlineDotNetClient client, string code)
        => client.Diagnostics.Where(d => d.Code == code).Select(d => d.Subject).Order(StringComparer.Ordinal);

    [Fact]
    public void Before_The_Members_And_Errors_Are_As_Declared_And_Only_The_Polymorphic_Problem_Is_Named()
    {
        var contracts = Contracts(BeforeClient.Value);

        Assert.Contains($"public sealed record GlareProblem({Bases}, string Glare) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains("global::System.Collections.Generic.IReadOnlyDictionary<string, string[]> Errors", contracts, StringComparison.Ordinal);
        // The variant's members arrive, its discriminator does not (#363): as before #368.
        Assert.Contains($"public record BeamProblem({Bases}, {LeftOut} string? Hue) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Equal(["Signals.Beam"], Warned(BeforeClient.Value, "SW2037"));
        Assert.Empty(Warned(BeforeClient.Value, "SW2029"));
    }

    [Fact]
    public void After_The_Members_And_Errors_Are_Nullable_And_Each_Operation_Is_Named()
    {
        var contracts = Contracts(AfterClient.Value);

        Assert.Contains($"public sealed record GlareProblem({Bases}, {LeftOut} string? Glare) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains("global::System.Collections.Generic.IReadOnlyDictionary<string, string[]>? Errors", contracts, StringComparison.Ordinal);
        Assert.Equal(["Signals.Beam", "Signals.Check", "Signals.Glare"], Warned(AfterClient.Value, "SW2037"));
        Assert.Equal(["Signals.Typed"], Warned(AfterClient.Value, "SW2029"));
    }

    [Fact]
    public async Task Before_The_Members_And_Errors_Arrive()
    {
        var client = BeforeClient.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Before));

        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));

        var (_, check) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(check!, "Value")!, "Errors")!)["hue"]);

        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);

        // Without its discriminator the answer is read as the base type, with its own member.
        var (_, beam) = await client.ResultAsync(backend, "SignalsClient", "BeamAsync");
        var problem = Member(beam!, "Value")!;
        Assert.Equal("BeamProblem", problem.GetType().Name);
        Assert.Equal("amber", Member(problem, "Hue"));
    }

    [Fact]
    public async Task After_The_Members_And_Errors_Do_Not_Arrive()
    {
        var client = AfterClient.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.After));

        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal(409, Member(Member(glare!, "Value")!, "Status"));
        Assert.Null(Member(Member(glare!, "Value")!, "Glare"));

        var (_, check) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync");
        Assert.Null(Member(Member(check!, "Value")!, "Errors"));

        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Null(Member(Member(typed!, "Value")!, "Errors"));
    }

    [Fact]
    public async Task A_Typical_Program_Before_Is_Read_As_Well_And_Its_Members_Arrive()
    {
        // CORS, authentication, authorization, SignalR, options and a service of its own before
        // AddProblemDetails(): all of the shared framework, so the order is read.
        var source = ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Typical + ProblemWriterOrderBackends.Before);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(BeforeClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam"], Warned(client, "SW2037"));

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
