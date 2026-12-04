using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Review of #214: a controller property that is bound from the request
/// (<c>[FromQuery] public string Tenant { get; set; }</c>) is read for every action of the
/// controller, and under <c>[ApiController]</c> a request without a required one is answered
/// with the automatic 400. Such properties are not modelled: the client has no parameter for
/// them. The first test pins what the framework does; the others, that a warning names the
/// property instead of silence.
/// </summary>
public sealed class BoundControllerPropertyTests
{
    private const string Backend = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("api/tenant")]
        public class TenantController : ControllerBase
        {
            [FromQuery, Required] public string Tenant { get; set; } = "";
            [FromHeader(Name = "X-Trace")] public string? Trace { get; set; }
            [BindProperty(SupportsGet = true)] public int Page { get; set; }

            // Not bound: no attribute.
            public string? Note { get; set; }

            [HttpGet("ping")] public string[] Ping() => [$"Ping {Tenant} {Trace ?? "-"} {Page}"];
        }

        [ApiController, Route("api/plain")]
        public class PlainController : ControllerBase
        {
            [HttpGet("ping")] public string[] Ping() => ["Ping"];
        }
        """;

    [Theory]
    [InlineData("/api/tenant/ping", "400")]
    [InlineData("/api/tenant/ping?Tenant=", "400")]
    [InlineData("/api/tenant/ping?Tenant=acme", "200 [\"Ping acme - 0\"]")]
    [InlineData("/api/tenant/ping?Tenant=acme&Page=3", "200 [\"Ping acme - 3\"]")]
    [InlineData("/api/tenant/ping?Tenant=acme&Page=x", "400")]
    public async Task The_Framework_Binds_And_Validates_A_Controller_Property_For_Every_Action(string url, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(answer, await backend.GetAsync(url));
    }

    [Fact]
    public void Each_Bound_Property_Is_Reported_By_Name()
    {
        // The default configuration: the validation arm is on, and still no arm comes of this.
        var client = InlineDotNetClient.Generate(Backend, validationArm: true);

        var warnings = client.Diagnostics.Where(d => d.Code == "SW2022").ToList();
        Assert.Equal(["Tenant.Page", "Tenant.Tenant", "Tenant.Trace"], warnings.Select(w => w.Subject).Order(StringComparer.Ordinal));
        Assert.All(warnings, w => Assert.Contains("no parameter", w.Message));
        Assert.Contains("'Tenant'", warnings.Single(w => w.Subject == "Tenant.Tenant").Message);
        // Not modelled: the method has no parameter and one arm.
        Assert.Contains("PingAsync(global::System.Threading.CancellationToken ct = default);", client.RestClients);
        Assert.Equal("string[]", client.Success("TenantPingResult"));
    }
}
