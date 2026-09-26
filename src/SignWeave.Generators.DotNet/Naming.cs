using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

internal static class Naming
{
    /// <summary>
    /// Reduces a fully-qualified <see cref="TypeId"/> to its simple C# name (no namespace,
    /// containing types, generic arity or <c>:union</c> suffix). Only the fallback for ids
    /// without a definition — emitters go through <see cref="TypeNameResolver"/>, which
    /// honours a type-level <c>[ClientRename]</c>.
    /// </summary>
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

    /// <summary>
    /// The prefix for the façade, options and DI-extension names: the configured
    /// <see cref="GeneratorOptions.ClientName"/> (validated at config load), otherwise the
    /// sanitized source project name.
    /// </summary>
    public static string ClientPrefix(Model model, GeneratorOptions options)
        => options.ClientName ?? SanitizeIdentifier(model.Header.SourceProjectName);

    /// <summary>
    /// Sanitizes an arbitrary string (typically <c>Model.Header.SourceProjectName</c>, which is
    /// derived from the backend project's file name and may contain <c>.</c> or other characters
    /// that are legal in a project file name but not in a bare C# identifier) into a valid,
    /// non-reserved C# identifier suitable for use as a type/method-name prefix.
    ///
    /// Invalid characters (anything that isn't a letter, digit, or underscore — including `.`)
    /// are dropped rather than replaced, so <c>"MyCompany.Core"</c> becomes <c>"MyCompanyCore"</c>, not
    /// <c>"MyCompany_Core"</c>. A leading digit is prefixed with `_` since C# identifiers can't start
    /// with one. An empty or all-invalid-characters input falls back to `_`.
    ///
    /// Deliberately independent of the `RootNamespace` fallback (`SignWeave.Build.TargetRouter`):
    /// that value governs `namespace X;` declarations, where dotted names are valid C# and
    /// should be preserved as-is.
    /// </summary>
    public static string SanitizeIdentifier(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
                sb.Append(ch);
        }

        if (sb.Length == 0)
            return "_";

        if (char.IsDigit(sb[0]))
            sb.Insert(0, '_');

        return sb.ToString();
    }
}
