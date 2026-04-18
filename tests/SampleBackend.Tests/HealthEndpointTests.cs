using System.Net;
using Xunit;

namespace SampleBackend.Tests;

public sealed class HealthEndpointTests : IClassFixture<ApiFactoryFixture>
{
    private readonly ApiFactoryFixture _factory;

    public HealthEndpointTests(ApiFactoryFixture factory) => _factory = factory;

    [Fact]
    public async Task Healthz_ReturnsOk()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"ok\"", body);
    }
}
