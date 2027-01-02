using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// A controller and another one named like its client's interface (#318): <c>ShopController</c>
/// gives <c>ShopClient</c> and <c>IShopClient</c>, <c>IShopController</c> the class
/// <c>IShopClient</c>, all in one namespace (CS0101). The one with the <c>I</c> gets <c>Api</c>
/// behind its name until no name is shared, as the façade does (<see cref="Naming.ClientPrefix"/>):
/// <c>IShopApiClient</c>, <c>client.Rest.IShopApi</c>. Hubs have a namespace of their own and the
/// same rule. Names are compared with their case, as C# compares them.
/// </summary>
internal static class ClientNames
{
    public static Model Distinct(Model model)
    {
        var rest = Renamed(model.Rest.Select(r => r.Name));
        var hubs = Renamed(model.Hubs.Select(h => h.Name));
        return rest.Count == 0 && hubs.Count == 0
            ? model
            : model with
            {
                Rest = [.. model.Rest.Select(r => rest.TryGetValue(r.Name, out var name) ? r with { Name = name } : r)],
                Hubs = [.. model.Hubs.Select(h => hubs.TryGetValue(h.Name, out var name) ? h with { Name = name } : h)],
            };
    }

    /// <summary>The names that change, each with its new one.</summary>
    private static Dictionary<string, string> Renamed(IEnumerable<string> names)
    {
        var taken = names.ToHashSet(StringComparer.Ordinal);
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        // Shorter names first: of Shop, IShop and IIShop only IShop moves, which frees IIShop.
        foreach (var name in taken.Where(n => n.StartsWith('I')).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).ToList())
        {
            if (!taken.Contains(name[1..]))
                continue;
            taken.Remove(name);
            var free = name + "Api";
            while (taken.Contains(free) || taken.Contains(free[1..]) || taken.Contains("I" + free))
                free += "Api";
            taken.Add(free);
            renamed.Add(name, free);
        }
        return renamed;
    }
}
