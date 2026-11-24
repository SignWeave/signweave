using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #229: a service that is injected into an action without <c>[FromServices]</c> is no parameter
/// of the client method. The first tests pin that ASP.NET Core injects a registered service,
/// and what it takes the parameter for when the type is not registered.
/// </summary>
public sealed class InjectedServiceRoundTripTests
{
    private const string Registration = "services.AddSingleton<IClock, FixedClock>();";

    private const string Backend = $$"""
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public interface IClock
        {
            string Now { get; }
        }

        public sealed class FixedClock : IClock
        {
            public string Now => "noon";
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                {{Registration}}
            }
        }

        public record Item(int Id);

        [ApiController, Route("api/clock")]
        public class ClockController : ControllerBase
        {
            [HttpGet] public string[] Get(IClock clock, int n) => [$"Get {clock.Now} {n}"];
            [HttpPost] public string[] Post(IClock clock, Item item) => [$"Post {clock.Now} {item.Id}"];
        }
        """;

    [Fact]
    public async Task The_Framework_Injects_A_Registered_Service_Without_An_Attribute()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        // No parameter of the request: ApiExplorer does not list the service.
        Assert.Equal(["GET api/clock n:Query", "POST api/clock item:Body"], backend.Describe(InlineBackend.Sources));
        Assert.Equal("200 [\"Get noon 5\"]", await backend.GetAsync("/api/clock?n=5"));
        Assert.Equal("200 [\"Post noon 7\"]", await backend.SendAsync("POST", "/api/clock", """{"id":7}"""));
    }

    [Fact]
    public async Task Without_The_Registration_The_Framework_Takes_The_Parameter_For_The_Body()
    {
        // Whether a type is a service is the container's to say, which the source of an action
        // does not show. Unregistered, the interface is a second body next to the real one, and
        // the framework does not start: a backend that runs has it registered.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => InlineBackend.HostAsync(Backend.Replace(Registration, string.Empty)));

        Assert.Contains("has more than one parameter that was specified or inferred as bound from request body", refused.Message);
        Assert.Contains("IClock clock", refused.Message);
    }

    [Fact]
    public async Task The_Client_Method_Has_No_Parameter_For_The_Service()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(["n"], client.Parameters("ClockClient", "GetAsync"));
        Assert.Equal(["body"], client.Parameters("ClockClient", "PostAsync"));
        Assert.Equal("GET /api/clock?n=5 → Get noon 5", await client.CallAsync(backend, "ClockClient", "GetAsync", 5));
        Assert.Equal("POST /api/clock → Post noon 7", await client.CallAsync(backend, "ClockClient", "PostAsync", client.Create("Item", 7)));
    }
}
