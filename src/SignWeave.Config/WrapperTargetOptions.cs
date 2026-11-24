namespace SignWeave.Config;

/// <summary>
/// Typed view of the target options of the adapters that add framework wrappers to the
/// TypeScript output (<c>vue</c>: composables, <c>react</c>: hooks). Values are validated when
/// the config is loaded.
/// </summary>
public sealed record WrapperTargetOptions
{
    internal const string RestWrappersKey = "restWrappers";

    /// <summary>
    /// Whether the wrappers of the REST clients are generated (default <c>true</c>). The hub
    /// wrappers are generated either way.
    /// </summary>
    public bool RestWrappers { get; init; } = true;

    public static WrapperTargetOptions From(TargetConfig? target) => new()
    {
        RestWrappers = target is null
            || !target.Options.TryGetValue(RestWrappersKey, out var value)
            || value as string != False,
    };

    private const string True = "true";
    private const string False = "false";

    /// <summary>YAML scalars reach the options bag as text; exactly these two spellings are taken.</summary>
    internal static bool IsBoolean(string text) => text is True or False;
}
