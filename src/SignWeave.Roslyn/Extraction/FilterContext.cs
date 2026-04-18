using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

internal sealed class FilterContext
{
    private readonly string _targetName;
    private readonly TargetConfig? _targetConfig;

    public FilterContext(string targetName, SignWeaveConfig? config)
    {
        _targetName = targetName;
        _targetConfig = ResolveTargetConfig(targetName, config);
    }

    public string TargetName => _targetName;

    /// <summary>
    /// Resolves the <see cref="FilterDecision"/> for a named type symbol.
    /// </summary>
    public FilterDecision Resolve(INamedTypeSymbol symbol)
    {
        var attributes = AttributeReader.Read(symbol);
        var fullName = symbol.OriginalDefinition.ToDisplayString(SymbolDisplayFormat);
        return FilterResolver.Resolve(attributes, fullName, _targetConfig, _targetName);
    }

    /// <summary>
    /// Packages the decision as a <see cref="FilterMetadata"/> keyed by the
    /// current target name — the IR's per-target dictionary then has exactly
    /// one entry (the active one).
    /// </summary>
    public FilterMetadata ToMetadata(FilterDecision decision)
    {
        return new FilterMetadata
        {
            PerTarget = new Dictionary<string, FilterDecision>(StringComparer.Ordinal)
            {
                [_targetName] = decision,
            },
        };
    }

    private static TargetConfig? ResolveTargetConfig(string targetName, SignWeaveConfig? config)
    {
        if (config is null)
            return null;
        foreach (var t in config.Targets)
        {
            if (string.Equals(t.Name, targetName, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    private static readonly SymbolDisplayFormat SymbolDisplayFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
