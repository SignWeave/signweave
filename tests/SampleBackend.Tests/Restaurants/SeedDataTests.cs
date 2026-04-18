using SampleBackend.Seeding;
using Xunit;

namespace SampleBackend.Tests.Restaurants;

public sealed class SeedDataTests
{
    [Fact]
    public void Seeds_Two_Restaurants_With_Stable_Ids()
    {
        var seed = SeedData.Restaurants.ToList();

        Assert.Equal(2, seed.Count);
        Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), seed[0].Id);
        Assert.Equal("Mama Lina's", seed[0].Name);
        Assert.Equal(Guid.Parse("22222222-2222-2222-2222-222222222222"), seed[1].Id);
        Assert.Equal("Tokyo Ramen", seed[1].Name);
    }

    [Fact]
    public void Mama_Linas_Has_Four_Menu_Items_With_Expected_Shape()
    {
        var mamaLinas = SeedData.Restaurants.First();

        Assert.Equal(4, mamaLinas.MenuItems.Count);
        Assert.Null(mamaLinas.Address.Line2);
        Assert.Contains(mamaLinas.MenuItems, m => m.Description is null);          // Insalata Caprese
        Assert.Contains(mamaLinas.MenuItems, m => m.IsAvailable is false);         // Tiramisu
    }

    [Fact]
    public void Tokyo_Ramen_Has_Address_Line2_Set()
    {
        var tokyo = SeedData.Restaurants.Skip(1).First();

        Assert.Equal("2. OG", tokyo.Address.Line2);
        Assert.Equal(4, tokyo.MenuItems.Count);
        Assert.Contains(tokyo.MenuItems, m => m.Description is null);              // Edamame
    }
}
