using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #229: a service of a concrete type that an action takes without <c>[FromServices]</c> is no
/// parameter of the generated .NET method, where the source registers the type. The backend is
/// <see cref="InlineBackends.Services"/>; what the framework injects is pinned by
/// <see cref="RegisteredServiceBindingTests"/>.
/// </summary>
public sealed class RegisteredServiceRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Services));

    [Theory]
    [InlineData("ClockAsync", "n")]
    [InlineData("ClockAndBodyAsync", "body")]
    [InlineData("TypedAsync", "")]
    [InlineData("MadeAsync", "")]
    [InlineData("BuiltAsync", "")]
    [InlineData("TriedAsync", "")]
    [InlineData("DescribedAsync", "")]
    [InlineData("ApiAsync", "")]
    [InlineData("HttpAsync", "")]
    [InlineData("RepoAsync", "")]
    [InlineData("HelperAsync", "")]
    [InlineData("KeyedNamedAsync", "")]
    // Not registered under its own type, or not at all, or with a source of its own: the body.
    [InlineData("StoreAsync", "body")]
    [InlineData("WorkerAsync", "body")]
    [InlineData("KeyedAsync", "body")]
    [InlineData("PlainAsync", "body")]
    [InlineData("ExplicitAsync", "body")]
    // A registration nobody calls is none.
    [InlineData("DeadAsync", "body")]
    // IHttpContextAccessor is a service; the form types are the request's form.
    [InlineData("AccessorAsync", "")]
    [InlineData("SettingsAsync", "")]
    [InlineData("FileAsync", "form")]
    public void A_Registered_Service_Is_No_Parameter_Of_The_Client_Method(string method, string parameters)
        => Assert.Equal(parameters, string.Join(",", Client.Value.Parameters("SvcClient", method)));

    [Fact]
    public async Task The_Client_Calls_The_Action_Without_The_Service()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);
        var client = Client.Value;

        Assert.Equal("GET /api/s/clock?n=5 → Clock noon 5", await client.CallAsync(backend, "SvcClient", "ClockAsync", 5));
        Assert.Equal("POST /api/s/clock → ClockAndBody noon 7", await client.CallAsync(backend, "SvcClient", "ClockAndBodyAsync", client.Create("Item", 7)));
        Assert.Equal("POST /api/s/typed → Typed typed", await client.CallAsync(backend, "SvcClient", "TypedAsync"));
        Assert.Equal("POST /api/s/made → Made made", await client.CallAsync(backend, "SvcClient", "MadeAsync"));
        Assert.Equal("POST /api/s/api → Api api", await client.CallAsync(backend, "SvcClient", "ApiAsync"));
        Assert.Equal("POST /api/s/http → Http True", await client.CallAsync(backend, "SvcClient", "HttpAsync"));
        Assert.Equal("POST /api/s/repo → Repo Item", await client.CallAsync(backend, "SvcClient", "RepoAsync"));
        Assert.Equal("POST /api/s/helper → Helper helper", await client.CallAsync(backend, "SvcClient", "HelperAsync"));
        Assert.Equal("POST /api/s/plain → Plain sent", await client.CallAsync(backend, "SvcClient", "PlainAsync", client.Create("Plain", "sent")));
        Assert.Equal("POST /api/s/dead → Dead sent", await client.CallAsync(backend, "SvcClient", "DeadAsync", client.Create("Dead", "sent")));
        Assert.Equal("POST /api/s/settings → Settings settings", await client.CallAsync(backend, "SvcClient", "SettingsAsync"));
        Assert.Equal("POST /api/s/accessor → Accessor True", await client.CallAsync(backend, "SvcClient", "AccessorAsync"));
    }

    [Fact]
    public void What_Is_Registered_Otherwise_Stays_A_Parameter_And_Is_Reported()
    {
        Assert.Equal(
            [
                "PlainSvc.Built: 'built' (Built) is registered as a service, but its controller has no [ApiController]",
                "PlainSvc.Clock: 'clock' (Clock) is registered as a service, but its controller has no [ApiController]",
                "PlainSvc.Made: 'made' (Made) is registered as a service, but its controller has no [ApiController]",
                // Injected, and visibly so: the type could be a body as well, and the operation has none.
                "Svc.Built: 'built' (Built) is registered as a service",
                "Svc.Keyed: 'keyed' (Keyed) is registered under a key, which [FromKeyedServices] names, not as a service of its own type",
                "Svc.Settings: 'settings' (Settings) is registered as a service",
                "Svc.Store: 'store' (Store) is registered as IStore, not as a service of its own type",
                "Svc.Worker: 'worker' (Worker) is registered as a hosted service (IHostedService), not as a service of its own type",
            ],
            Client.Value.Diagnostics.Where(d => d.Code == "SW2052")
                .Select(d => $"{d.Subject}: {d.Message.Split([": only there", ", so the framework"], StringSplitOptions.None)[0]}")
                .Order(StringComparer.Ordinal));
    }
}
