using SignWeave.Core.IR;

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
    /// Apply a <see cref="NamingConvention"/> to an arbitrary identifier.
    /// </summary>
    public static string Apply(string name, NamingConvention convention)
    {
        if (string.IsNullOrEmpty(name))
            return name;

        return convention switch
        {
            NamingConvention.AsWritten => name,
            NamingConvention.CamelCase => char.ToLowerInvariant(name[0]) + name[1..],
            NamingConvention.PascalCase => char.ToUpperInvariant(name[0]) + name[1..],
            NamingConvention.SnakeCase => InsertSeparators(name, '_', upper: false),
            NamingConvention.KebabCase => InsertSeparators(name, '-', upper: false),
            NamingConvention.ScreamingSnakeCase => InsertSeparators(name, '_', upper: true),
            _ => name,
        };
    }

    private static string InsertSeparators(string name, char separator, bool upper)
    {
        var chars = new System.Text.StringBuilder(name.Length * 2);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c))
                chars.Append(separator);
            chars.Append(upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }
        return chars.ToString();
    }
}
