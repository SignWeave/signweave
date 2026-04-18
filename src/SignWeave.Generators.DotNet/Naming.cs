using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

internal static class Naming
{
    public static string TypeIdToCsName(TypeId id)
    {
        var value = id.Value;
        if (value.EndsWith(":union", StringComparison.Ordinal))
            value = value[..^":union".Length];

        var genericIdx = value.IndexOf('<', StringComparison.Ordinal);
        if (genericIdx >= 0)
            value = value[..genericIdx];

        var dotIdx = value.LastIndexOf('.');
        return dotIdx >= 0 ? value[(dotIdx + 1)..] : value;
    }
}
