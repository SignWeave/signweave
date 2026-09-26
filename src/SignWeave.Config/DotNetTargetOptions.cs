namespace SignWeave.Config;

/// <summary>
/// Typed view of the <c>dotnet</c> adapter's target options. Values are validated when the
/// config is loaded; <c>null</c> means "not set, use the default".
/// </summary>
public sealed record DotNetTargetOptions
{
    internal const string RootNamespaceKey = "rootNamespace";
    internal const string ClientNameKey = "clientName";

    /// <summary>Root namespace of the generated client (default <c>{SourceProject}.Client</c>).</summary>
    public string? RootNamespace { get; init; }

    /// <summary>
    /// Prefix for the façade, options and DI names (<c>{ClientName}Client</c>,
    /// <c>Add{ClientName}Client</c>, …). Default: the sanitized source project name.
    /// </summary>
    public string? ClientName { get; init; }

    public static DotNetTargetOptions From(TargetConfig? target) => new()
    {
        RootNamespace = Read(target, RootNamespaceKey),
        ClientName = Read(target, ClientNameKey),
    };

    private static string? Read(TargetConfig? target, string key)
        => target is not null && target.Options.TryGetValue(key, out var value) ? value as string : null;
}
