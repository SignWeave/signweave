using SampleBackend.Common;
using SampleBackend.Restaurants;
using Xunit;

namespace SampleBackend.Tests.Restaurants;

public sealed class InMemoryRestaurantStoreTests
{
    private static readonly Address SomeAddress = new("X 1", null, "Berlin", "10961", "DE");

    private static RestaurantDetails Make(Guid id, string name) => new(id, name, SomeAddress, []);

    [Fact]
    public async Task GetAsync_Returns_Match()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var store = new InMemoryRestaurantStore([Make(id, "A")]);

        var result = await store.GetAsync(id, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("A", result!.Name);
    }

    [Fact]
    public async Task GetAsync_Returns_Null_For_Unknown()
    {
        var store = new InMemoryRestaurantStore([]);

        var result = await store.GetAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task ListAsync_Returns_First_Page_With_Cursor_When_More_Available()
    {
        var store = new InMemoryRestaurantStore(
        [
            Make(Guid.Parse("11111111-1111-1111-1111-111111111111"), "A"),
            Make(Guid.Parse("22222222-2222-2222-2222-222222222222"), "B"),
        ]);

        var page = await store.ListAsync(pageSize: 1, cursor: null, CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal("A", page.Items[0].Name);
        Assert.NotNull(page.NextCursor);
    }

    [Fact]
    public async Task ListAsync_Returns_Last_Page_With_Null_Cursor()
    {
        var store = new InMemoryRestaurantStore(
        [
            Make(Guid.Parse("11111111-1111-1111-1111-111111111111"), "A"),
            Make(Guid.Parse("22222222-2222-2222-2222-222222222222"), "B"),
        ]);

        var page = await store.ListAsync(pageSize: 1, cursor: "1", CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal("B", page.Items[0].Name);
        Assert.Null(page.NextCursor);
    }
}
