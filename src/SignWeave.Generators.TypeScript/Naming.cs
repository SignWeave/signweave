using SignWeave.Core.IR;
using SignWeave.WireNaming;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// TS-side naming helpers. Translates IR identifiers into the form they take
/// in emitted TypeScript files.
/// </summary>
internal static class Naming
{
    /// <summary>
    /// Reduces a fully-qualified <see cref="TypeId"/> like
    /// <c>"Test.Orders.Page&lt;T&gt;"</c> to its TS-side simple name (<c>Page</c>).
    /// Drops trailing <c>:union</c> suffix used for polymorphic <see cref="UnionType"/>s.
    /// Only the fallback for ids without a definition — emitters go through
    /// <see cref="TypeNameResolver"/>, which honours a type-level <c>[ClientRename]</c>.
    /// </summary>
    public static string TypeIdToTsName(TypeId id)
    {
        var value = id.Value;
        if (value.EndsWith(":union", StringComparison.Ordinal))
            value = value[..^":union".Length];

        // Strip generic suffix if present.
        var genericIdx = value.IndexOf('<', StringComparison.Ordinal);
        if (genericIdx >= 0)
            value = value[..genericIdx];

        // Drop everything before the last dot.
        var dotIdx = value.LastIndexOf('.');
        return dotIdx >= 0 ? value[(dotIdx + 1)..] : value;
    }

    /// <summary>
    /// Returns the TS-side property name for a field, applying the surrounding
    /// JSON property naming convention. <see cref="FieldShape.WireName"/> wins
    /// when set (it represents an explicit <c>[JsonPropertyName]</c> override).
    /// </summary>
    public static string FieldName(FieldShape field, NamingConvention propertyNaming)
        => field.WireName ?? Apply(field.Name, propertyNaming);

    /// <summary>
    /// The wire name a naming policy gives a C# name, exactly as System.Text.Json computes it
    /// (#126): the server writes that name, so the TypeScript type has to have it.
    /// </summary>
    public static string Apply(string name, NamingConvention convention) => JsonNaming.Apply(name, convention);
}
