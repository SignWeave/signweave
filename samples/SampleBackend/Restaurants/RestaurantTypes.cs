using SampleBackend.Common;

namespace SampleBackend.Restaurants;

public sealed record MenuItem(Guid Id, string Name, string? Description, int PriceCents, bool IsAvailable);

/// <summary>A restaurant entry as it appears in listings.</summary>
public sealed record RestaurantSummary(Guid Id, string Name, Address Address);

/// <summary>A restaurant with its full menu.</summary>
public sealed record RestaurantDetails(Guid Id, string Name, Address Address, IReadOnlyList<MenuItem> MenuItems);
