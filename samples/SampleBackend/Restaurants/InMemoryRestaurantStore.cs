using SampleBackend.Common;

namespace SampleBackend.Restaurants;

public sealed class InMemoryRestaurantStore : IRestaurantStore
{
    private readonly IReadOnlyList<RestaurantDetails> _all;

    public InMemoryRestaurantStore(IEnumerable<RestaurantDetails> seed)
    {
        _all = seed.ToList();
    }

    public Task<Page<RestaurantSummary>> ListAsync(int pageSize, string? cursor, CancellationToken ct)
    {
        var start = string.IsNullOrEmpty(cursor) ? 0 : int.Parse(cursor);
        var slice = _all.Skip(start).Take(pageSize).ToList();
        var items = slice.Select(r => new RestaurantSummary(r.Id, r.Name, r.Address)).ToList();
        var nextIndex = start + slice.Count;
        var nextCursor = nextIndex < _all.Count ? nextIndex.ToString() : null;
        return Task.FromResult(new Page<RestaurantSummary>(items, nextCursor));
    }

    public Task<RestaurantDetails?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(_all.FirstOrDefault(r => r.Id == id));
}
