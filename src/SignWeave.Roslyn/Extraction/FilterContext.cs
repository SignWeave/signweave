using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

internal sealed class FilterContext
{
    private readonly string _targetName;
    private readonly TargetConfig? _targetConfig;

    // What was asked about, for AttributeEffects: an attribute on a symbol nothing asked about
    // has no effect (#56).
    private readonly HashSet<ISymbol> _read = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> _typeInclusion = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> _refusedRenames = new(SymbolEqualityComparer.Default);

    /// <summary>What resolving the attributes found to say (SW4004, SW4005); the extractor takes it over.</summary>
    public List<SignWeaveDiagnostic> Diagnostics { get; } = [];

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
    /// Whether the target generates the TanStack Query building blocks (ADR 0041): a <c>vue</c>
    /// or <c>react</c> target with <c>tanstackQuery: true</c>.
    /// </summary>
    public bool GeneratesTanStackQuery
        => Adapter is Adapters.Vue or Adapters.React && WrapperTargetOptions.From(_targetConfig).TanStackQuery;

    /// <summary>
    /// Resolves the <see cref="FilterDecision"/> for a named type symbol.
    /// </summary>
    public FilterDecision Resolve(INamedTypeSymbol symbol)
    {
        var attributes = AttributeReader.Read(symbol);
        var fullName = symbol.OriginalDefinition.ToDisplayString(SymbolDisplayFormat);
        var decision = FilterResolver.Resolve(attributes, fullName, _targetConfig, _targetName, Adapter);

        // The target's renames entry, which a [ClientRename] for the target wins over (#85).
        var attributeRename = FilterResolver.AttributeRename(attributes, _targetName, Adapter);
        var entry = _targetConfig?.RenameOf(fullName);
        if (entry is { } matched)
        {
            _matchedRenames.Add(matched.Key);
            if (attributeRename is not null && attributeRename != matched.Name && _reportedRenames.Add(matched.Key))
            {
                Diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.IneffectiveConfigKey,
                    RenamePath(matched.Key),
                    $"has no effect: [ClientRename(\"{attributeRename}\")] on {fullName} renames it for the target '{_targetName}', and the attribute wins over the config. "
                    + "Delete the entry, or the attribute."));
            }
        }

        decision = attributeRename is null && entry is { } configured
            ? WithUsableConfigRename(decision, configured.Key)
            : WithUsableRename(decision, symbol, "type");
        _typeInclusion[symbol.OriginalDefinition] = decision.IsIncluded;
        Recorder?.Type(symbol, decision, attributeRename is not null ? RenameAttributeAt(symbol) : entry is { } source ? RenamePath(source.Key) : null);
        return decision;
    }

    /// <summary>
    /// What an explaining extraction records of the decisions (#83); null on the generation path,
    /// which therefore does nothing it did not do before.
    /// </summary>
    public FilterRecorder? Recorder { get; init; }

    private string RenameAttributeAt(ISymbol symbol)
        => Recorder!.AttributeLocation(symbol, "ClientRenameAttribute") is { } location ? $"[ClientRename] at {location}" : "[ClientRename]";

    // The keys of the target's renames that named a type something asked about, and those
    // already reported (#85).
    private readonly HashSet<string> _matchedRenames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedRenames = new(StringComparer.Ordinal);

    private string RenamePath(string key) => $"targets[{_targetName}].renames.{key}";

    /// <summary>
    /// The decision without a name from the target's renames that cannot be one for this target:
    /// the checks a <c>[ClientRename]</c> goes through (#56), reported as an entry without effect (#85).
    /// </summary>
    private FilterDecision WithUsableConfigRename(FilterDecision decision, string key)
    {
        if (decision.RenamedTo is not { } name || RenameNames.WhyNot(name, Adapter, isType: true) is not { } why)
            return decision;

        if (_reportedRenames.Add(key))
            Diagnostics.Add(new SignWeaveDiagnostic(DiagnosticCatalog.IneffectiveConfigKey, RenamePath(key), $"has no effect: '{name}' {why}. The type keeps its name."));
        return decision with { RenamedTo = null };
    }

    /// <summary>
    /// SW5004 for each key of the target's renames that named nothing something asked about and
    /// is no type of the backend's own projects either (#85). A type of the backend that the
    /// client does not have is not reported, as a <c>[ClientRename]</c> on it is not (#176).
    /// </summary>
    public void ReportUnmatchedRenames(IEnumerable<IAssemblySymbol> owned, ICollection<SignWeaveDiagnostic> warnings)
    {
        var unmatched = _targetConfig?.Renames.Keys.Where(key => !_matchedRenames.Contains(key)).ToList() ?? [];
        if (unmatched.Count == 0)
            return;

        var names = owned.SelectMany(assembly => TypeNames(assembly.GlobalNamespace)).ToHashSet(StringComparer.Ordinal);
        foreach (var key in unmatched)
        {
            var typeName = TargetConfig.TypeNameKey(key);
            if (names.Contains(typeName))
                continue;

            var suggestion = Spelling.Suggest(typeName, names);
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.UnknownConfigType,
                RenamePath(key),
                $"the backend has no type '{key}', so the entry renames nothing. Write the type's full name, with its namespace and containing types."
                + (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?")));
        }
    }

    private static IEnumerable<string> TypeNames(INamespaceSymbol ns)
        => ns.GetTypeMembers().SelectMany(NestedTypes).Select(t => t.ToDisplayString(SymbolDisplayFormat))
            .Concat(ns.GetNamespaceMembers().SelectMany(TypeNames));

    private static IEnumerable<INamedTypeSymbol> NestedTypes(INamedTypeSymbol type)
        => type.GetTypeMembers().SelectMany(NestedTypes).Prepend(type);

    /// <summary>
    /// The decision without a new name that cannot be one for this target (#56): a name that is
    /// no identifier or is a keyword is not applied, and SW4005 says why. The attribute takes
    /// any string, and the client would not compile with it.
    /// </summary>
    private FilterDecision WithUsableRename(FilterDecision decision, ISymbol symbol, string kind)
        => decision.RenamedTo is { } name && !IsUsable(name, symbol, kind) ? decision with { RenamedTo = null } : decision;

    private bool IsUsable(string name, ISymbol symbol, string kind)
    {
        if (RenameNames.WhyNot(name, Adapter, isType: kind == "type") is not { } why)
            return true;

        if (_refusedRenames.Add(symbol.OriginalDefinition))
        {
            Diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.AttributeWithoutEffect,
                SubjectOf(symbol),
                $"[ClientRename(\"{name}\")] is not applied for the target '{_targetName}': '{name}' {why}. The {kind} keeps its name."));
        }

        return false;
    }

    private static string SubjectOf(ISymbol symbol)
        => symbol is INamedTypeSymbol ? symbol.ToDisplayString() : $"{symbol.ContainingType.ToDisplayString()}.{symbol.Name}";

    /// <summary>
    /// Whether a property of a type can have a client-side name of its own (#56). The TypeScript
    /// family cannot give it one: its types are the JSON the client parses and writes
    /// (<c>JSON.parse(text) as T</c>, <c>JSON.stringify(body)</c>), in REST bodies and in hub
    /// payloads alike, so a member's name is its wire name, and another name would need a
    /// mapping of every payload in both directions. The .NET client has <c>[JsonPropertyName]</c>.
    /// </summary>
    public bool RenamesProperties => Adapter is not (Adapters.TypeScript or Adapters.Vue or Adapters.React);

    /// <summary>
    /// What the SignWeave attributes on a property of a type ask for this target: the name from
    /// a <c>[ClientRename]</c> that applies to it, and whether an include or an exclude stands
    /// there, which has no effect on a property.
    /// </summary>
    public (string? RenamedTo, bool HasIncludeOrExclude) ResolveProperty(IPropertySymbol property)
    {
        _read.Add(property.OriginalDefinition);
        var attributes = AttributeReader.Read(property);
        if (attributes is null)
            return (null, false);

        var renamedTo = FilterResolver.Resolve(attributes, property.Name, target: null, _targetName, Adapter).RenamedTo;
        if (renamedTo is not null && !IsUsable(renamedTo, property, "member"))
            renamedTo = null;
        return (renamedTo, attributes.HasInclude || attributes.HasExclude);
    }

    /// <summary>
    /// The name a member of a form's DTO has in a client that has a form type of its own, from a
    /// <c>[ClientRename]</c> on the property (#56); null where it keeps the name its form key
    /// gives it. The form key is never changed. The .NET client has a record for a form; the
    /// TypeScript family takes an object whose keys are the form keys, so the rename is not
    /// applied there and SW4004 says so. An include or an exclude has no effect, as on any
    /// property.
    /// </summary>
    public string? ResolveFormMember(IPropertySymbol property)
    {
        var first = !WasRead(property);
        var (renamedTo, hasIncludeOrExclude) = ResolveProperty(property);
        var subject = SubjectOf(property);
        if (hasIncludeOrExclude && first)
        {
            Diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.AttributeWithoutEffect,
                subject,
                "[ClientInclude] and [ClientExclude] have no effect on a property: a form has the members the server binds, on every target."));
        }

        if (renamedTo is null || RenamesProperties)
            return renamedTo;

        Diagnostics.Add(new SignWeaveDiagnostic(
            DiagnosticCatalog.PropertyRenameNotApplied,
            subject,
            $"[ClientRename(\"{renamedTo}\")] is not applied for the target '{_targetName}': a TypeScript client takes a form as an object whose keys are the "
            + "form keys the server binds. Scope the rename to the targets that apply it (Targets = new[] { \"dotnet\" })."));
        return null;
    }

    /// <summary>Whether <see cref="ResolveMember"/> or <see cref="ResolveProperty"/> was asked about the member.</summary>
    public bool WasRead(ISymbol member) => _read.Contains(member.OriginalDefinition);

    /// <summary>Whether the type is included for this target; null when nothing asked about it.</summary>
    public bool? InclusionOf(INamedTypeSymbol type)
        => _typeInclusion.TryGetValue(type.OriginalDefinition, out var included) ? included : null;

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
        _read.Add(member.OriginalDefinition);
        var attributes = AttributeReader.Read(member);

        // No member-level SignWeave attribute → inherit the class inclusion. The member keeps
        // its own source name (a class rename does not cascade onto its members).
        if (attributes is null)
        {
            var inherited = classDecision with { RenamedTo = null };
            Recorder?.Member(member, inherited, renameSource: null, inherited: classDecision);
            return inherited;
        }

        var kind = member.ContainingType.TypeKind == TypeKind.Interface ? "event" : "method";

        // The member carries its own SignWeave attribute. Resolve it in isolation from config
        // (see remarks): only its attribute arms and the default apply.
        var fullName = member.OriginalDefinition.ToDisplayString(SymbolDisplayFormat);
        var memberDecision = WithUsableRename(FilterResolver.Resolve(attributes, fullName, target: null, _targetName, Adapter), member, kind);

        // An explicit include/exclude that applies to THIS target wins. Anything else (a
        // rename-only attribute, or an include/exclude scoped to other targets) inherits the
        // class inclusion while keeping the member's own rename.
        var own = memberDecision.Reason is "Attribute:ClientExclude" or "Attribute:ClientInclude";
        var result = own ? memberDecision : classDecision with { RenamedTo = memberDecision.RenamedTo };
        Recorder?.Member(member, result, result.RenamedTo is null ? null : RenameAttributeAt(member), inherited: own ? null : classDecision);
        return result;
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
