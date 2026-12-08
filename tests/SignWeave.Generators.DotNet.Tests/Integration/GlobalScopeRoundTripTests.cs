using System.Reflection;
using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #358: a middleware's 400 <c>ProblemDetails</c> declared with <c>scope: answered</c>. The
/// operation with model validation's 400 gets the pair, as with an entry without the key; a
/// <c>GET</c> and a <c>DELETE</c> without input keep what they are without the entry, and the
/// middleware's answer to them arrives as a status they do not declare; against a hosted backend.
/// </summary>
public sealed class GlobalScopeRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Untold = new(() => InlineDotNetClient.Generate(
        GlobalScopeBackends.Kiosk(ProblemPairBackends.Without, discriminator: false), ConfigLoader.Parse(GlobalScopeBackends.Config), validationArm: true));

    private static readonly Lazy<InlineDotNetClient> Told = new(() => InlineDotNetClient.Generate(
        GlobalScopeBackends.Kiosk(ProblemPairBackends.Without, discriminator: true), ConfigLoader.Parse(GlobalScopeBackends.ConfigWithDiscriminator), validationArm: true));

    private const string Problem = "global::Backend.Client.Contracts.ProblemDetails";

    [Fact]
    public void Only_The_Operation_That_Answers_400_Gets_The_Arm()
    {
        var unscoped = InlineDotNetClient.Generate(
            GlobalScopeBackends.Kiosk(ProblemPairBackends.Without, discriminator: false), ConfigLoader.Parse(GlobalScopeBackends.Unscoped), validationArm: true);
        var without = InlineDotNetClient.Generate(
            GlobalScopeBackends.Kiosk(ProblemPairBackends.Without, discriminator: false), validationArm: true);
        var client = Untold.Value;

        // The pair, as with the entry without the key.
        Assert.Contains($"public sealed record BadRequest({Problem}? Value) : BeaconsRenameResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal(Declaration(unscoped, "RenameAsync"), Declaration(client, "RenameAsync"));
        // The BadRequest() in the action's code counts: its arm is the unscoped one as well.
        Assert.Equal(Declaration(unscoped, "LegacyAsync"), Declaration(client, "LegacyAsync"));
        Assert.Contains($"public sealed record BadRequest({Problem}? Value) : BeaconsLegacyResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal(
            Arm(unscoped, "BeaconsLegacyResult"),
            Arm(client, "BeaconsLegacyResult"));
        // The GET and the DELETE are what they are without the entry: no result, no 400.
        Assert.Equal(Declaration(without, "GetAsync"), Declaration(client, "GetAsync"));
        Assert.Equal(Declaration(without, "RemoveAsync"), Declaration(client, "RemoveAsync"));
        Assert.DoesNotContain(": BeaconsGetResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(": BeaconsRemoveResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains(": BeaconsGetResult(400);", unscoped.RestClients, StringComparison.Ordinal);
        var warning = Assert.Single(client.Diagnostics, d => d.Code == "SW2038");
        Assert.Contains("1 operation answers", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW5002");
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task Without_A_Discriminator_Both_Problems_Arrive_As_ProblemDetails_Where_The_Arm_Is(string setup)
    {
        var client = Untold.Value;
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator: false));

        var (_, refused) = await client.ResultAsync(backend, "BeaconsClient", "RenameAsync", 1, client.Create("BeaconDraft", new object?[] { null }));
        var (_, sealedOne) = await client.ResultAsync(backend, "BeaconsClient", "RenameAsync", 0, client.Create("BeaconDraft", "Signal"));

        Assert.Equal("BadRequest", refused!.GetType().Name);
        Assert.Equal("One or more validation errors occurred.", Member(Member(refused, "Value")!, "Title"));
        Assert.Equal("BadRequest", sealedOne!.GetType().Name);
        Assert.Equal("Beacon 0 is sealed", Member(Member(sealedOne, "Value")!, "Title"));
    }

    [Fact]
    public void With_A_Discriminator_The_Arm_Has_A_Member_Per_Form()
    {
        var client = Told.Value;

        Assert.Contains(
            "public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? ValidationProblemDetails = null, " + Problem + "? ProblemDetails = null) : BeaconsRenameResult(400);",
            client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(": BeaconsGetResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code is "SW2038" or "SW2004" or "SW5002");
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without)]
    [InlineData(ProblemPairBackends.BeforeWithPages)]
    public async Task With_A_Discriminator_Each_Problem_Arrives_As_Its_Kind_Where_The_Arm_Is(string setup)
    {
        var client = Told.Value;
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator: true));

        var (_, refused) = await client.ResultAsync(backend, "BeaconsClient", "RenameAsync", 1, client.Create("BeaconDraft", new object?[] { null }));
        var (_, sealedOne) = await client.ResultAsync(backend, "BeaconsClient", "RenameAsync", 0, client.Create("BeaconDraft", "Signal"));

        Assert.Contains("Name", ((IReadOnlyDictionary<string, string[]>)Member(Member(refused!, "ValidationProblemDetails")!, "Errors")!).Keys);
        Assert.Null(Member(refused!, "ProblemDetails"));
        Assert.Equal("Beacon 0 is sealed", Member(Member(sealedOne!, "ProblemDetails")!, "Title"));
        Assert.Null(Member(sealedOne!, "ValidationProblemDetails"));
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without, false)]
    [InlineData(ProblemPairBackends.BeforeWithPages, false)]
    [InlineData(ProblemPairBackends.Without, true)]
    [InlineData(ProblemPairBackends.BeforeWithPages, true)]
    public async Task The_Middlewares_400_To_An_Operation_Without_The_Arm_Arrives_In_The_Catch_All_Arm(string setup, bool discriminator)
    {
        var client = discriminator ? Told.Value : Untold.Value;
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator));

        // What the operations answer otherwise arrives as before.
        Assert.Equal("Ok", (await RawResultAsync(client, backend, "GetAsync", 1))!.GetType().Name);
        Assert.Equal("NoContent", (await RawResultAsync(client, backend, "RemoveAsync", 1))!.GetType().Name);

        // The middleware can answer any operation: where the operation has no 400, the answer is
        // Unexpected, with its status and its text; EnsureSuccess() throws it as ApiException.
        foreach (var method in (string[])["GetAsync", "RemoveAsync"])
        {
            var unexpected = (await RawResultAsync(client, backend, method, 0))!;
            Assert.Equal("Unexpected", unexpected.GetType().Name);
            Assert.Equal(400, Member(unexpected, "Status"));
            Assert.Contains("Beacon 0 is sealed", (string)Member(unexpected, "Body")!, StringComparison.Ordinal);
        }
    }

    /// <summary>What a method of the client returned, as it is: the arm that arrived.</summary>
    private static async Task<object?> RawResultAsync(InlineDotNetClient client, InlineBackend backend, string method, params object?[] arguments)
    {
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var type = client.Type("BeaconsClient");
        var task = (Task)type.GetMethod(method)!.Invoke(Activator.CreateInstance(type, http, null), [.. arguments, CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    [Theory]
    [InlineData(ProblemPairBackends.Without, false)]
    [InlineData(ProblemPairBackends.BeforeWithPages, false)]
    [InlineData(ProblemPairBackends.Without, true)]
    [InlineData(ProblemPairBackends.BeforeWithPages, true)]
    public async Task The_BadRequest_Of_The_Actions_Code_Arrives_Typed(string setup, bool discriminator)
    {
        var client = discriminator ? Told.Value : Untold.Value;
        await using var backend = await InlineBackend.HostAsync(GlobalScopeBackends.Kiosk(setup, discriminator));

        var refused = (await RawResultAsync(client, backend, "LegacyAsync", 0))!;

        Assert.Equal("BadRequest", refused.GetType().Name);
        Assert.Equal("Bad Request", Member(Member(refused, "Value")!, "Title"));
        Assert.Equal("Ok", (await RawResultAsync(client, backend, "LegacyAsync", 1))!.GetType().Name);
    }

    /// <summary>The records of a result type, e.g. its <c>BadRequest</c>.</summary>
    private static string Arm(InlineDotNetClient client, string result)
        => string.Join("\n", client.RestClients.Split('\n').Where(line => line.Contains($": {result}(", StringComparison.Ordinal)));

    /// <summary>The declaration of a client method in the generated interface, e.g. <c>Task&lt;Beacon&gt; GetAsync(…)</c>.</summary>
    private static string Declaration(InlineDotNetClient client, string method)
        => client.RestClients.Split('\n').First(line => line.Contains($" {method}(", StringComparison.Ordinal)).Trim();

    private static object? Member(object value, string name)
        => value.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!.GetValue(value);
}
