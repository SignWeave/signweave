using YamlDotNet.Serialization;

namespace SignWeave.Config;

/// <summary>
/// One consumer of the generated clients: a named surface generated with one adapter (ADR 0022).
/// </summary>
public sealed record TargetConfig
{
    /// <summary>
    /// The consumer id, selected by <c>--target</c> or the MSBuild <c>GeneratorTarget</c> and
    /// matched by <c>Targets</c> strings in <c>[ClientInclude/Exclude/Rename]</c>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>The generator (<see cref="Adapters"/>). Defaults to <see cref="Name"/>.</summary>
    public string? Adapter { get; init; }

    /// <summary>
    /// Default output directory, relative to the <c>signweave.yaml</c>. <c>--out</c> or the
    /// MSBuild <c>OutputDir</c> wins over it.
    /// </summary>
    public string? Output { get; init; }

    /// <summary>Has no effect (SW5002); removed in 1.0.0-beta.1.</summary>
    public string? Extends { get; init; }

    /// <summary>Type-name glob patterns to include. Empty list = include everything unless excluded.</summary>
    public List<string> Include { get; init; } = [];

    /// <summary>Type-name glob patterns to exclude. Wins over include.</summary>
    public List<string> Exclude { get; init; } = [];

    /// <summary>
    /// New names for this target, by the full name of a type, a controller or a hub (#85, ADR
    /// 0004 addendum): the counterpart to a type-level <c>[ClientRename]</c>, which wins over an
    /// entry. A nested type is <c>Outer.Inner</c> (or <c>Outer+Inner</c>), a generic one is
    /// named by its definition (<c>Page</c> or <c>Page&lt;T&gt;</c>). Validated at load
    /// (<see cref="ConfigLoader"/>); whether the backend has the type is known at extraction.
    /// </summary>
    public Dictionary<string, string?> Renames { get; init; } = [];

    /// <summary>Free-form per-adapter options bag. Adapters interpret their own keys.</summary>
    public Dictionary<string, object?> Options { get; init; } = [];

    /// <summary>
    /// The entry of <see cref="Renames"/> for a type, by its full name as the filters match it
    /// (<c>Ns.Outer.Inner</c>, a generic type without its type parameters): the key as written
    /// and the new name; null without one.
    /// </summary>
    public (string Key, string Name)? RenameOf(string fullTypeName)
    {
        foreach (var (key, name) in Renames)
        {
            if (name is not null && string.Equals(TypeNameKey(key), fullTypeName, StringComparison.Ordinal))
                return (key, name);
        }
        return null;
    }

    /// <summary>
    /// A key of <see cref="Renames"/> as the filters name a type: <c>+</c> of a nested type's
    /// metadata name is a <c>.</c>, and the type parameters of a generic type (<c>&lt;T&gt;</c>,
    /// <c>`1</c>) are left out.
    /// </summary>
    public static string TypeNameKey(string key)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(key.Trim().Replace('+', '.'), "`[0-9]+", string.Empty);
        // Innermost type parameter lists first, so Outer<T>.Inner<Dictionary<K, V>> loses all of them.
        string previous;
        do
        {
            previous = name;
            name = System.Text.RegularExpressions.Regex.Replace(name, "<[^<>]*>", string.Empty);
        }
        while (name != previous);
        return name;
    }

    /// <summary>The adapter this consumer is generated with: <see cref="Adapter"/>, else <see cref="Name"/>.</summary>
    [YamlIgnore]
    public string? ResolvedAdapter => Adapter ?? Name;
}
