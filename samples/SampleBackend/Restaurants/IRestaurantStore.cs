using SampleBackend.Common;

namespace SampleBackend.Restaurants;

public interface IRestaurantStore
{
    Task<Page<RestaurantSummary>> ListAsync(int pageSize, string? cursor, CancellationToken ct);

    Task<RestaurantDetails?> GetAsync(Guid id, CancellationToken ct);
}
