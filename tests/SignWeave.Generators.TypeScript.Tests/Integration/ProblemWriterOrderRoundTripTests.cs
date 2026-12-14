using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #368: where <c>Startup.Configure</c> calls <c>AddProblemDetails()</c> before
/// <c>AddControllers()</c>, the members and errors that a controller action hands to the problem
/// writer arrive, and the client has them as declared; after it, as before #368. Each client, in
/// Node with the shipped adapter, against its own backend on a local port.
/// </summary>
public sealed class ProblemWriterOrderRoundTripTests
{
    private static IReadOnlyList<EmittedFile> Generate(string calls)
        => RecordedRequests.Generate(InlineBackend.Compile(ProblemWriterOrderBackends.Beacon(calls)));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Before = new(() => Generate(ProblemWriterOrderBackends.Before));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> After = new(() => Generate(ProblemWriterOrderBackends.After));

    private static string Schema(IReadOnlyList<EmittedFile> files) => files.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void Before_The_Members_And_Errors_Are_Required_After_Optional()
    {
        Assert.Contains("    glare: string;\n", Schema(Before.Value), StringComparison.Ordinal);
        Assert.Contains("    errors: { [key: string]: string[] };\n", Schema(Before.Value), StringComparison.Ordinal);
        Assert.Contains("    glare?: string;\n", Schema(After.Value), StringComparison.Ordinal);
        Assert.Contains("    errors?: { [key: string]: string[] };\n", Schema(After.Value), StringComparison.Ordinal);
        // The variant's members arrive, its discriminator does not (#363): optional in either order.
        Assert.Contains("    hue?: string;\n", Schema(Before.Value), StringComparison.Ordinal);
        Assert.Contains("    hue?: string;\n", Schema(After.Value), StringComparison.Ordinal);
    }

    private const string Script = """
        import { createSignalsClient } from "./rest-client";
        import { createHttpAdapter } from "./runtime/http-client";

        async function main(): Promise<void> {
            const signals = createSignalsClient(createHttpAdapter({ baseUrl: url }));
            const glare = await signals.glare();
            if (!glare.unexpected && glare.status === 409) console.log("RESULT glare " + String(glare.body?.glare));
            const check = await signals.check();
            if (!check.unexpected && check.status === 422) console.log("RESULT check " + JSON.stringify(check.body?.errors ?? null));
            const typed = await signals.typed();
            if (!typed.unexpected && typed.status === 400) console.log("RESULT typed " + JSON.stringify(typed.body?.errors ?? null));
        }

        main().catch((e: unknown) => console.log("failed: " + (e instanceof Error ? e.message : String(e))));
        """;

    /// <summary>A backend by its set-up, and whether the members arrive there.</summary>
    private static (string Source, bool Arrive) SetUp(string name) => name switch
    {
        "before" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Before), true),
        "after" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.After), false),
        // A Program.cs with the calls of the shared framework it typically has before AddProblemDetails().
        "typical" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Typical + ProblemWriterOrderBackends.Before), true),
        // #382: a middleware that uses IProblemDetailsService; a writer the backend registers.
        "middleware" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Before, ProblemWriterOrderBackends.UseRefusal, ProblemWriterOrderBackends.Refusal), true),
        "writer" => (ProblemWriterOrderBackends.Beacon("builder.Services.AddSingleton<IProblemDetailsWriter, TideWriter>(); " + ProblemWriterOrderBackends.Before, more: ProblemWriterOrderBackends.OwnWriter), false),
        "mvc in a helper" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.FirstThenHelper, more: ProblemWriterOrderBackends.Quay), true),
        "problems in a helper" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.HelperFirst, more: ProblemWriterOrderBackends.Crate), true),
        // #396: an if with an else that calls AddProblemDetails() first in every branch; branches that differ, the one with MVC first running.
        "if/else alike" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Branching("==", alike: true), more: ProblemWriterOrderBackends.KioskApi), true),
        "if/else differ" => (ProblemWriterOrderBackends.Beacon(ProblemWriterOrderBackends.Branching("==", alike: false), more: ProblemWriterOrderBackends.KioskApi), false),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [TypeScriptTheory(Timeout = 60_000)]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("typical")]
    [InlineData("middleware")]
    [InlineData("writer")]
    [InlineData("mvc in a helper")]
    [InlineData("problems in a helper")]
    [InlineData("if/else alike")]
    [InlineData("if/else differ")]
    public async Task The_Members_And_Errors_Arrive_Only_Where_The_Order_Is_Read_As_Before(string name)
    {
        var (source, arrive) = SetUp(name);
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));
        // The client agrees with the wire: the same schema as for the plain order it has.
        Assert.Equal(Schema((arrive ? Before : After).Value), Schema(files));
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));

        Assert.Equal(
            arrive
                ? ["RESULT glare bright", """RESULT check {"hue":["Too pale."]}""", """RESULT typed {"hue":["Too pale."]}"""]
                // MVC's writer, or the backend's own, which writes every problem with its own members.
                : ["RESULT glare undefined", "RESULT check null", "RESULT typed null"],
            output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
