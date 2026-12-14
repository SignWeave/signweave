using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #368, #382, #383: where <c>Startup.Configure</c> calls <c>AddProblemDetails()</c> before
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

    [Fact]
    public async Task A_Middleware_That_Uses_IProblemDetailsService_Leaves_The_Order_Read_And_Its_Members_Arrive()
    {
        // #382: the middleware asks the service, which asks the writers in the order they were
        // registered; it registers nothing.
        var source = ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Before, ProblemWriterOrderBackends.UseRefusal, ProblemWriterOrderBackends.Refusal);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(BeforeClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam"], Warned(client, "SW2037"));

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);
        // The middleware is in the pipeline, and writes through the service.
        using var refused = new HttpRequestMessage(HttpMethod.Get, "/signals/glare");
        refused.Headers.Add("X-Refuse", "1");
        using var answer = await backend.Http.SendAsync(refused);
        Assert.Equal(400, (int)answer.StatusCode);
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    // Registered before the calls.
    [InlineData("builder.Services.AddSingleton<IProblemDetailsWriter, TideWriter>(); " + ProblemWriterOrderBackends.Before,
        "builder.Services.AddSingleton<IProblemDetailsWriter, TideWriter>() names IProblemDetailsWriter where it can register a service")]
    [InlineData("builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IProblemDetailsWriter, TideWriter>()); " + ProblemWriterOrderBackends.Before,
        "names IProblemDetailsWriter where it can register a service")]
    // Put at the front after them.
    [InlineData(ProblemWriterOrderBackends.Before + " builder.Services.Insert(0, ServiceDescriptor.Singleton<IProblemDetailsWriter, TideWriter>());",
        "names IProblemDetailsWriter where it can register a service")]
    // A descriptor whose type the source does not show, put at the front.
    [InlineData(ProblemWriterOrderBackends.Before + " builder.Services.Insert(0, TideDescriptors.Writer());",
        "builder.Services.Insert(0, TideDescriptors.Writer()) changes the service collection with a descriptor whose service type the source does not show")]
    // The service replaced.
    [InlineData(ProblemWriterOrderBackends.Before + " builder.Services.Replace(ServiceDescriptor.Singleton<IProblemDetailsService, TideService>());",
        "names IProblemDetailsService where it can register a service")]
    public async Task A_Writer_Or_A_Service_The_Backend_Registers_Leaves_The_Order_Unread_And_The_Members_Do_Not_Arrive(string calls, string why)
    {
        // #382: such a writer, or the service, writes every problem itself.
        var source = ProblemWriterOrderBackends.Beacon(calls, more: ProblemWriterOrderBackends.OwnWriter);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(AfterClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam", "Signals.Check", "Signals.Glare"], Warned(client, "SW2037"));
        Assert.Contains(why, client.Diagnostics.First(d => d.Code == "SW2037").Message, StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal(409, Member(Member(glare!, "Value")!, "Status"));
        Assert.Null(Member(Member(glare!, "Value")!, "Glare"));
    }

    [Theory]
    [InlineData(ProblemWriterOrderBackends.FirstThenHelper, ProblemWriterOrderBackends.Quay)]
    [InlineData(ProblemWriterOrderBackends.HelperFirst, ProblemWriterOrderBackends.Crate)]
    public async Task AddProblemDetails_First_Through_An_Extension_Method_Is_Read_And_Its_Members_Arrive(string calls, string helper)
    {
        // #383: MVC later in an extension method of the backend's own, or AddProblemDetails() in
        // one that Program.cs calls first: the first call on the builder's Services decides.
        var source = ProblemWriterOrderBackends.Beacon(calls, more: helper);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(BeforeClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam"], Warned(client, "SW2037"));
        Assert.Empty(Warned(client, "SW2029"));

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));
        var (_, check) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(check!, "Value")!, "Errors")!)["hue"]);
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);
    }

    [Fact]
    public async Task Where_The_Order_Is_Not_Read_The_Key_Says_It_And_The_Members_Arrive()
    {
        // #383: a static method that is no extension method is not followed; the key says what
        // the source does not show.
        var source = ProblemWriterOrderBackends.Beacon("TideStartup.ConfigureServices(builder.Services);", more: """
            public static class TideStartup
            {
                public static void ConfigureServices(IServiceCollection services)
                {
                    services.AddProblemDetails();
                    services.AddControllers();
                }
            }
            """);
        var unread = InlineDotNetClient.Generate(source);
        var client = InlineDotNetClient.Generate(source, SignWeave.Config.ConfigLoader.Parse("responses:\n  problemDetailsOrder: beforeControllers\n"));

        Assert.Equal(Contracts(AfterClient.Value), Contracts(unread));
        Assert.Contains("set responses.problemDetailsOrder: beforeControllers in signweave.yaml", unread.Diagnostics.First(d => d.Code == "SW2037").Message, StringComparison.Ordinal);
        Assert.Equal(Contracts(BeforeClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam"], Warned(client, "SW2037"));

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);
    }

    [Theory]
    // The else runs: the entry assembly of the test host is no Kiosk.Tool.
    [InlineData("==")]
    // The if runs.
    [InlineData("!=")]
    public async Task An_If_With_An_Else_That_Calls_AddProblemDetails_First_In_Every_Branch_Is_Read_And_Its_Members_Arrive(string compare)
    {
        // #396: the name of the entry assembly read into a bool, the same helper in both branches.
        var source = ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Branching(compare, alike: true), more: ProblemWriterOrderBackends.KioskApi);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(BeforeClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam"], Warned(client, "SW2037"));
        Assert.Empty(Warned(client, "SW2029"));

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal("bright", Member(Member(glare!, "Value")!, "Glare"));
        var (_, check) = await client.ResultAsync(backend, "SignalsClient", "CheckAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(check!, "Value")!, "Errors")!)["hue"]);
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        Assert.Equal(["Too pale."], ((IReadOnlyDictionary<string, string[]>)Member(Member(typed!, "Value")!, "Errors")!)["hue"]);
    }

    [Theory]
    // The else runs, with MVC first: the members do not arrive.
    [InlineData("==", false)]
    // The if runs, with AddProblemDetails() first: they arrive.
    [InlineData("!=", true)]
    public async Task Branches_That_Decide_Differently_Leave_The_Order_Unread_And_The_Members_Arrive_Only_Where_The_Branch_That_Runs_Calls_AddProblemDetails_First(string compare, bool arrive)
    {
        // #396: which branch runs is not known to the client, so it keeps the members optional.
        var source = ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Branching(compare, alike: false), more: ProblemWriterOrderBackends.KioskApi);
        var client = InlineDotNetClient.Generate(source);

        Assert.Equal(Contracts(AfterClient.Value), Contracts(client));
        Assert.Equal(["Signals.Beam", "Signals.Check", "Signals.Glare"], Warned(client, "SW2037"));
        Assert.Contains(
            "the branches of if (isTool) decide the order differently (if: AddProblemDetails() first; else: MVC first); AddProblemDetails() called directly after the builder is created, before that, is read",
            client.Diagnostics.First(d => d.Code == "SW2037").Message,
            StringComparison.Ordinal);

        await using var backend = await InlineBackend.HostAsync(source);
        var (_, glare) = await client.ResultAsync(backend, "SignalsClient", "GlareAsync");
        Assert.Equal(409, Member(Member(glare!, "Value")!, "Status"));
        Assert.Equal(arrive ? "bright" : null, Member(Member(glare!, "Value")!, "Glare"));
        var (_, typed) = await client.ResultAsync(backend, "SignalsClient", "TypedAsync");
        var errors = (IReadOnlyDictionary<string, string[]>?)Member(Member(typed!, "Value")!, "Errors");
        Assert.Equal(arrive ? ["Too pale."] : null, errors?["hue"]);
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
