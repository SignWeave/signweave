using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #229: a service of a concrete type that an action takes without <c>[FromServices]</c> is no
/// parameter of the generated TypeScript method, where the source registers the type. The
/// backend is <see cref="InlineBackends.Services"/>; what the framework injects is pinned by
/// <c>RegisteredServiceBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RegisteredServiceRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Services)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    [Theory]
    [InlineData("clock(params: SvcClockParams, options?: RequestOptions)")]
    [InlineData("clockAndBody(body: Item, options?: RequestOptions)")]
    [InlineData("typed(options?: RequestOptions)")]
    [InlineData("made(options?: RequestOptions)")]
    [InlineData("built(options?: RequestOptions)")]
    [InlineData("tried(options?: RequestOptions)")]
    [InlineData("described(options?: RequestOptions)")]
    [InlineData("api(options?: RequestOptions)")]
    [InlineData("http(options?: RequestOptions)")]
    [InlineData("repo(options?: RequestOptions)")]
    [InlineData("helper(options?: RequestOptions)")]
    [InlineData("keyedNamed(options?: RequestOptions)")]
    // Not registered under its own type, or not at all, or with a source of its own: the body.
    [InlineData("store(body: Store, options?: RequestOptions)")]
    [InlineData("worker(body: Worker, options?: RequestOptions)")]
    [InlineData("keyed(body: Keyed, options?: RequestOptions)")]
    [InlineData("plain(body: Plain, options?: RequestOptions)")]
    [InlineData("explicit(body: Built, options?: RequestOptions)")]
    // A registration nobody calls is none; IHttpContextAccessor is a service.
    [InlineData("dead(body: Dead, options?: RequestOptions)")]
    [InlineData("accessor(options?: RequestOptions)")]
    [InlineData("settings(options?: RequestOptions)")]
    public void A_Registered_Service_Is_No_Parameter_Of_The_Client_Method(string signature)
        => Assert.Contains("    " + signature, File("rest-client.ts"));

    [Theory]
    [InlineData("Typed")]
    [InlineData("Tried")]
    [InlineData("Api")]
    [InlineData("Helper")]
    [InlineData("Repo")]
    public void The_Type_Of_A_Service_Is_Not_Generated(string type)
        => Assert.DoesNotContain($"export interface {type}", File("schema.ts"));

    private const string Script = """
        import { createSvcClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const svc = createSvcClient(adapter);
            await svc.clock({ n: 5 });
            await svc.clockAndBody({ Id: 7 });
            await svc.typed();
            await svc.api();
            await svc.repo();
            await svc.helper();
            await svc.plain({ Name: "sent" });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Calls_The_Action_Without_The_Service()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} {request.Body} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/s/clock?n=5  → 200 [\"Clock noon 5\"]",
                "POST /api/s/clock {\"Id\":7} → 200 [\"ClockAndBody noon 7\"]",
                "POST /api/s/typed  → 200 [\"Typed typed\"]",
                "POST /api/s/api  → 200 [\"Api api\"]",
                "POST /api/s/repo  → 200 [\"Repo Item\"]",
                "POST /api/s/helper  → 200 [\"Helper helper\"]",
                "POST /api/s/plain {\"Name\":\"sent\"} → 200 [\"Plain sent\"]",
            ],
            answers);
    }
}
