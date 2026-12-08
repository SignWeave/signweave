using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #352: under <c>AddProblemDetails()</c>, registered after <c>AddControllers()</c>, a
/// <c>ProblemDetails</c> subclass that a controller action hands to the problem writer arrives
/// without its own members. The client has them nullable, the arm keeps the type; one client
/// reads the answers of both orders of the calls, against a hosted backend.
/// </summary>
public sealed class ProblemSubclassMembersRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(ProblemSubclassBackends.Kiosk(ProblemSubclassBackends.After)));

    private const string Bases = "string? Type, string? Title, int? Status, string? Detail, string? Instance";

    private const string LeftOut = "[property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]";

    // A request may leave heat out: null is not sent (#223), as before.
    private const string Heat = LeftOut + " int? Heat = null";

    private static string Contracts(InlineDotNetClient client) => client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

    [Fact]
    public void The_Own_Members_Are_Nullable_And_The_Hierarchy_Stays()
    {
        var contracts = Contracts(Client.Value);

        // A null flavor is not sent either: the server refuses a request without it, as one with null.
        Assert.Contains($"public record FlavorProblem({Bases}, {LeftOut} string? Flavor, {Heat}) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public sealed record SpicyProblem({Bases}, string? Flavor, int? Heat, {LeftOut} int? Scoville) : FlavorProblem(Type, Title, Status, Detail, Instance, Flavor, Heat);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public record PolyProblem({Bases}, {LeftOut} string? Taste) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public sealed record HotProblem({Bases}, string? Taste, {LeftOut} int? Glow) : PolyProblem(Type, Title, Status, Detail, Instance, Taste);", contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record Conflict(global::Backend.Client.Contracts.FlavorProblem? Value) : KioskGetResult(409);", Client.Value.RestClients, StringComparison.Ordinal);
        Assert.Equal(
            ["Kiosk.Get", "Kiosk.Lit", "Kiosk.Poly", "Kiosk.Rank", "Kiosk.Spicy"],
            Client.Value.Diagnostics.Where(d => d.Code == "SW2037").Select(d => d.Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Without_AddProblemDetails_Nothing_Changes()
    {
        var client = InlineDotNetClient.Generate(ProblemSubclassBackends.Kiosk(ProblemSubclassBackends.Without));
        var contracts = Contracts(client);

        Assert.Contains($"public record FlavorProblem({Bases}, string Flavor, {Heat}) : ProblemDetails(Type, Title, Status, Detail, Instance);", contracts, StringComparison.Ordinal);
        Assert.Contains($"public sealed record SpicyProblem({Bases}, string Flavor, int? Heat, int Scoville) : FlavorProblem(Type, Title, Status, Detail, Instance, Flavor, Heat);", contracts, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2037");
    }

    [Theory]
    [InlineData(ProblemSubclassBackends.After, false)]
    [InlineData(ProblemSubclassBackends.Before, true)]
    [InlineData(ProblemSubclassBackends.Without, true)]
    public async Task Through_The_Problem_Writer_The_Members_Arrive_Only_Where_Mvcs_Writer_Does_Not_Write_It(string setup, bool withMembers)
    {
        // One client, generated from the backend with AddProblemDetails(), whatever the order.
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(setup));

        var (_, flavor) = await client.ResultAsync(backend, "KioskClient", "GetAsync", 0);
        Assert.Equal("Conflict", flavor!.GetType().Name);
        var problem = Member(flavor, "Value")!;
        Assert.Equal("Flavor clash", Member(problem, "Title"));
        Assert.Equal(withMembers ? "sour" : null, Member(problem, "Flavor"));
        Assert.Equal(withMembers ? 3 : null, Member(problem, "Heat"));
        // The extensions arrive in every set-up.
        Assert.Equal("k-7", ((System.Collections.IDictionary)Member(problem, "Extensions")!)["kioskId"]!.ToString());

        var (_, spicy) = await client.ResultAsync(backend, "KioskClient", "SpicyAsync", 0);
        Assert.Equal("Conflict", spicy!.GetType().Name);
        var hot = Member(spicy, "Value")!;
        Assert.Equal(withMembers ? 5000 : null, Member(hot, "Scoville"));
        Assert.Equal(withMembers ? "hot" : null, Member(hot, "Flavor"));
    }

    [Theory]
    [InlineData(ProblemSubclassBackends.After)]
    [InlineData(ProblemSubclassBackends.Before)]
    public async Task Written_As_It_Is_The_Members_Arrive(string setup)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(setup));

        var (_, result) = await client.ResultAsync(backend, "KioskClient", "ClashAsync", 0);

        Assert.Equal("Conflict", result!.GetType().Name);
        Assert.Equal("sour", Member(Member(result, "Value")!, "Flavor"));
    }

    [Fact]
    public async Task As_A_Request_Body_It_Is_Sent_And_Read_Back()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(ProblemSubclassBackends.After));

        var sent = client.Create("FlavorProblem", null, "Taste", null, null, null, "sweet", 1);
        var (_, result) = await client.ResultAsync(backend, "KioskClient", "TasteAsync", sent);

        // The server read it, which it would not without flavor (required), and wrote it back.
        Assert.Equal("FlavorProblem", result!.GetType().Name);
        Assert.Equal("sweet", Member(result, "Flavor"));
        Assert.Equal("Taste", Member(result, "Title"));
    }

    [Theory]
    [InlineData(ProblemSubclassBackends.After)]
    [InlineData(ProblemSubclassBackends.Before)]
    [InlineData(ProblemSubclassBackends.Without)]
    public async Task The_Content_Type_Tells_The_Problem_From_A_Json_Body_Of_The_Status(string setup)
    {
        // The problem writer writes application/problem+json, Conflict<Lamp> application/json:
        // both bodies of the 409 are typed in every set-up.
        Assert.Contains(
            "public sealed record Conflict(global::Backend.Client.Contracts.FlavorProblem? FlavorProblem = null, global::Backend.Client.Contracts.Lamp? Lamp = null) : KioskLitResult(409);",
            Client.Value.RestClients,
            StringComparison.Ordinal);
        Assert.DoesNotContain(Client.Value.Diagnostics, d => d.Code == "SW2004");
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(setup));

        var (_, problem) = await client.ResultAsync(backend, "KioskClient", "LitAsync", 0);
        Assert.Equal("Conflict", problem!.GetType().Name);
        Assert.Null(Member(problem, "Lamp"));
        Assert.Equal("Flavor clash", Member(Member(problem, "FlavorProblem")!, "Title"));

        var (_, lamp) = await client.ResultAsync(backend, "KioskClient", "LitAsync", 1);
        Assert.Equal("Conflict", lamp!.GetType().Name);
        Assert.Null(Member(lamp, "FlavorProblem"));
        Assert.Equal("red", Member(Member(lamp, "Lamp")!, "Shade"));
    }

    [Fact]
    public async Task A_Null_Member_Of_A_Request_Is_Not_Sent_Wherever_It_Is()
    {
        // Scoville, hot and rank are nullable for what the client reads only: a null is not
        // written, also before a member that has to be given, so the server applies its default.
        Assert.Contains(
            $"public sealed record RankProblem({Bases}, {LeftOut} int? Scoville, {LeftOut} string? Flavor, {LeftOut} bool? Hot, {LeftOut} int? Rank) : ProblemDetails(Type, Title, Status, Detail, Instance);",
            Contracts(Client.Value),
            StringComparison.Ordinal);
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(ProblemSubclassBackends.After));

        // A null of an int or a bool would be refused (400): the server read the request, so the
        // keys were left out, and wrote its defaults back.
        var (_, result) = await client.ResultAsync(backend, "KioskClient", "RateAsync", client.Create("RankProblem", null, "Rate", null, null, null, null, "sweet", null, 4));
        Assert.Equal("RankProblem", result!.GetType().Name);
        Assert.Equal(0, Member(result, "Scoville"));
        Assert.Equal(false, Member(result, "Hot"));
        Assert.Equal(4, Member(result, "Rank"));
        using var withNull = await backend.Http.PostAsync("/kiosk/rate", new StringContent("""{"scoville":null,"flavor":"sweet","rank":4}""", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(400, (int)withNull.StatusCode);

        // A member the server demands, left out: the server refuses the request, as it does a null.
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => client.ResultAsync(backend, "KioskClient", "RateAsync", client.Create("RankProblem", null, "Rate", null, null, null, 1, "sweet", true, null)));
        Assert.Contains("status 400", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProblemSubclassBackends.After, "PolyProblem", null)]
    [InlineData(ProblemSubclassBackends.Before, "PolyProblem", "smoky")]
    [InlineData(ProblemSubclassBackends.Without, "HotProblem", "smoky")]
    public async Task A_Polymorphic_Problem_Without_Its_Discriminator_Is_Read_As_The_Base(string setup, string type, string? taste)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ProblemSubclassBackends.Kiosk(setup));

        var (_, result) = await client.ResultAsync(backend, "KioskClient", "PolyAsync");

        Assert.Equal("Conflict", result!.GetType().Name);
        var problem = Member(result, "Value")!;
        Assert.Equal("Too hot", Member(problem, "Title"));
        // Under AddProblemDetails() no discriminator arrives, in either order: the serializer
        // reads the base, whose members are optional. Without it the variant arrives.
        Assert.Equal(type, problem.GetType().Name);
        Assert.Equal(taste, Member(problem, "Taste"));
    }

    /// <summary>Code of a caller's own that reads the members with a check, and treats the subclass as its base.</summary>
    private const string Caller = """
        #nullable enable
        using Backend.Client.Contracts;

        public static class Caller
        {
            public static FlavorProblem Assign(SpicyProblem problem) => problem;

            public static string Flavor(FlavorProblem problem) => problem.Flavor ?? "unknown";

            public static int Heat(SpicyProblem problem) => (problem.Heat ?? 0) + (problem.Scoville ?? 0);
        }
        """;

    [Fact]
    public void Code_That_Checks_The_Members_Compiles()
    {
        var assembly = Client.Value.CompileWith(Caller);

        Assert.NotNull(assembly.GetType("Caller"));
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
