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
