using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SampleBackend.Common;
using SampleBackend.Restaurants;
using Xunit;

namespace SampleBackend.Tests.Restaurants;

public sealed class RestaurantsEndpointsTests : IClassFixture<ApiFactoryFixture>
{
    private static readonly JsonSerializerOptions Json = CreateOptions();

    private readonly ApiFactoryFixture _factory;

    public RestaurantsEndpointsTests(ApiFactoryFixture factory) => _factory = factory;

    [Fact]
    public async Task List_Returns_Both_Seeded_Restaurants()
    {
        using var client = _factory.CreateClient();

        var page = await client.GetFromJsonAsync<Page<RestaurantSummary>>("/restaurants?pageSize=10", Json);

        Assert.NotNull(page);
        Assert.Equal(2, page!.Items.Count);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task List_Honors_PageSize_And_Returns_Cursor()
    {
        using var client = _factory.CreateClient();

        var page = await client.GetFromJsonAsync<Page<RestaurantSummary>>("/restaurants?pageSize=1", Json);

        Assert.NotNull(page);
        Assert.Single(page!.Items);
        Assert.NotNull(page.NextCursor);
    }

    [Fact]
    public async Task Details_Returns_404_For_Unknown_Id()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync($"/restaurants/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Details_Returns_RestaurantDetails_With_Menu()
    {
        using var client = _factory.CreateClient();
        var mamaLinasId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var details = await client.GetFromJsonAsync<RestaurantDetails>($"/restaurants/{mamaLinasId}", Json);

        Assert.NotNull(details);
        Assert.Equal("Mama Lina's", details!.Name);
        Assert.Equal(4, details.MenuItems.Count);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}
