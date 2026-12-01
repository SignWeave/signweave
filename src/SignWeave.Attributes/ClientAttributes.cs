namespace SignWeave;

/// <summary>
/// Explicitly includes a type, method, or property in SignWeave code generation.
/// Overrides any include/exclude rules in <c>signweave.yaml</c>.
/// </summary>
/// <remarks>
/// If <see cref="Targets"/> is empty, the element is included for all configured targets.
/// Otherwise it is included only for the listed target names (e.g. <c>"typescript"</c>, <c>"dotnet"</c>).
/// </remarks>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum |
    AttributeTargets.Interface | AttributeTargets.Method | AttributeTargets.Property,
    AllowMultiple = false,
    Inherited = false)]
public sealed class ClientIncludeAttribute : Attribute
{
    public string[] Targets { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Explicitly excludes a type, method, or property from SignWeave code generation.
/// Takes precedence over <see cref="ClientIncludeAttribute"/> and config rules.
/// </summary>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum |
    AttributeTargets.Interface | AttributeTargets.Method | AttributeTargets.Property,
    AllowMultiple = false,
    Inherited = false)]
public sealed class ClientExcludeAttribute : Attribute
{
    public string[] Targets { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Classifies a controller action as a query: it only reads, so a client may send it again by
/// itself and keep and share its result, whatever its HTTP method. Meant for an action that reads
/// through a <c>POST</c>: a search with a body, a preview, a calculation.
/// </summary>
/// <remarks>
/// <para>
/// Without it, <c>GET</c>, <c>HEAD</c> and <c>OPTIONS</c> are queries and every other HTTP method is
/// a mutation. The attribute wins over the <c>operations</c> patterns of <c>signweave.yaml</c>.
/// The classification is the backend's, the same for every target, so the attribute has no
/// <c>Targets</c>.
/// </para>
/// <para>
/// It has no effect on the .NET client target, which calls every operation the same way. It has
/// no effect on a hub method either: hub methods are not classified. Not inherited: an override
/// is classified by its own attributes.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class ClientQueryAttribute : Attribute
{
}

/// <summary>
/// Classifies a controller action as a mutation: it changes something, so a client sends it only
/// when the caller asks, once, whatever its HTTP method. Meant for a <c>GET</c> with side
/// effects, such as a link that confirms or accepts something.
/// </summary>
/// <remarks>
/// <para>
/// Without it, <c>GET</c>, <c>HEAD</c> and <c>OPTIONS</c> are queries and every other HTTP method is
/// a mutation. The attribute wins over the <c>operations</c> patterns of <c>signweave.yaml</c>.
/// The classification is the backend's, the same for every target, so the attribute has no
/// <c>Targets</c>.
/// </para>
/// <para>
/// It has no effect on the .NET client target, which calls every operation the same way. It has
/// no effect on a hub method either: hub methods are not classified. Not inherited: an override
/// is classified by its own attributes.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class ClientMutationAttribute : Attribute
{
}

/// <summary>
/// Renames a type, method, or property in the generated client output.
/// </summary>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum |
    AttributeTargets.Interface | AttributeTargets.Method | AttributeTargets.Property,
    AllowMultiple = true,
    Inherited = false)]
public sealed class ClientRenameAttribute : Attribute
{
    public ClientRenameAttribute(string newName)
    {
        NewName = newName;
    }

    public string NewName { get; }

    /// <summary>
    /// Target names this rename applies to. Empty means all targets.
    /// </summary>
    public string[] Targets { get; set; } = Array.Empty<string>();
}
