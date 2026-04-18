using SampleBackend.Common;
using SampleBackend.Restaurants;

namespace SampleBackend.Seeding;

public static class SeedData
{
    public static IEnumerable<RestaurantDetails> Restaurants { get; } =
    [
        new RestaurantDetails(
            Id: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Name: "Mama Lina's",
            Address: new Address("Mehringdamm 42", null, "Berlin", "10961", "DE"),
            MenuItems:
            [
                new MenuItem(Guid.Parse("11111111-1111-1111-1111-000000000001"), "Pizza Margherita", "Tomato, mozzarella, basil",     1290, IsAvailable: true),
                new MenuItem(Guid.Parse("11111111-1111-1111-1111-000000000002"), "Pasta Carbonara",  "Guanciale, pecorino, egg yolk", 1450, IsAvailable: true),
                new MenuItem(Guid.Parse("11111111-1111-1111-1111-000000000003"), "Insalata Caprese", null,                              890, IsAvailable: true),
                new MenuItem(Guid.Parse("11111111-1111-1111-1111-000000000004"), "Tiramisu",         "Mascarpone, espresso, cocoa",    690, IsAvailable: false),
            ]),

        new RestaurantDetails(
            Id: Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Name: "Tokyo Ramen",
            Address: new Address("Skalitzer Straße 12", "2. OG", "Berlin", "10999", "DE"),
            MenuItems:
            [
                new MenuItem(Guid.Parse("22222222-2222-2222-2222-000000000001"), "Tonkotsu Ramen",   "12-hour pork bone broth",        1490, IsAvailable: true),
                new MenuItem(Guid.Parse("22222222-2222-2222-2222-000000000002"), "Gyoza (5 pcs)",    "Pan-fried pork dumplings",        690, IsAvailable: true),
                new MenuItem(Guid.Parse("22222222-2222-2222-2222-000000000003"), "Edamame",          null,                              490, IsAvailable: true),
                new MenuItem(Guid.Parse("22222222-2222-2222-2222-000000000004"), "Matcha Ice Cream", "House-made, served cold",         590, IsAvailable: true),
            ]),
    ];
}
