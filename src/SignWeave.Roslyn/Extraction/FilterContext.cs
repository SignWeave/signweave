using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

internal sealed class FilterContext
{
    private readonly string _targetName;
    private readonly TargetConfig? _targetConfig;

    /// <param name="targetName">The consumer to extract for, or an adapter id (ADR 0022).</param>
    /// <param name="config">The parsed <c>signweave.yaml</c>, if any.</param>
    public FilterContext(string targetName, SignWeaveConfig? config)
    {
        _targetName = targetName;
        _targetConfig = config?.FindTarget(targetName);
        Adapter = _targetConfig?.ResolvedAdapter ?? targetName;
    }

    /// <summary>The consumer name: the key of the IR's per-target filter metadata.</summary>
    public string TargetName => _targetName;

    /// <summary>The consumer's adapter; without a config block, the target name itself.</summary>
    public string Adapter { get; }

    /// <summary>
    /// Resolves the <see cref="FilterDecision"/> for a named type symbol.
    /// </summary>
    public FilterDecision Resolve(INamedTypeSymbol symbol)
    {
        var attributes = AttributeReader.Read(symbol);
        var fullName = symbol.OriginalDefinition.ToDisplayString(SymbolDisplayFormat);
        return FilterResolver.Resolve(attributes, fullName, _targetConfig, _targetName, Adapter);
    }

    /// <summary>
    /// Resolves the <see cref="FilterDecision"/> for a member (a controller action or a hub
    /// method), composing the member's own SignWeave attributes with the already-resolved
    /// class-level <paramref name="classDecision"/>.
    /// </summary>
    /// <remarks>
    /// Precedence — most-specific wins:
    /// <list type="number">
    ///   <item>A member carrying an explicit <c>[ClientExclude]</c>/<c>[ClientInclude]</c> that
    ///   applies to the current target overrides the class decision.</item>
    ///   <item>A member with no SignWeave filter attribute — or only a rename, or an
    ///   include/exclude scoped to other targets — inherits the class inclusion, so a
    ///   class-level exclude still cascades to its members and a class-level include is kept.</item>
    /// </list>
    /// Config-level (type-scoped) include/exclude globs are intentionally NOT re-evaluated at
    /// member granularity: they were already applied to the containing class, and matching a
    /// method's display name against class/namespace globs would produce wrong results. That is
    /// why the member decision is resolved with <c>target: null</c>.
    /// </remarks>
    public FilterDecision ResolveMember(ISymbol member, FilterDecision classDecision)
    {
        var attributes = AttributeReader.Read(member);

        // No member-level SignWeave attribute → inherit the class inclusion. The member keeps
        // its own source name (a class rename does not cascade onto its members).
        if (attributes is null)
            return classDecision with { RenamedTo = null };

        // The member carries its own SignWeave attribute. Resolve it in isolation from config
        // (see remarks): only its attribute arms and the default apply.
        var fullName = member.OriginalDefinition.ToDisplayString(SymbolDisplayFormat);
        var memberDecision = FilterResolver.Resolve(attributes, fullName, target: null, _targetName, Adapter);

        // An explicit include/exclude that applies to THIS target wins. Anything else (a
        // rename-only attribute, or an include/exclude scoped to other targets) inherits the
        // class inclusion while keeping the member's own rename.
        return memberDecision.Reason is "Attribute:ClientExclude" or "Attribute:ClientInclude"
            ? memberDecision
            : classDecision with { RenamedTo = memberDecision.RenamedTo };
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

    private static readonly SymbolDisplayFormat SymbolDisplayFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
