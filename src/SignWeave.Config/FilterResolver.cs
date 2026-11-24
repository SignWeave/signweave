using SignWeave.Core.IR;

namespace SignWeave.Config;

public static class FilterResolver
{
    /// <summary>
    /// Resolves the <see cref="FilterDecision"/> for one symbol, for one target.
    /// </summary>
    /// <param name="attributes">Attribute facts from the source symbol. Null when the symbol has no SignWeave attributes.</param>
    /// <param name="fullTypeName">The fully-qualified name of the symbol, matched against glob patterns.</param>
    /// <param name="target">The target-config block for the current target. Null when no config was supplied.</param>
    /// <param name="targetName">The consumer's name (e.g. <c>"admin"</c>), or the adapter id when there is no config.</param>
    /// <param name="adapter">
    /// The consumer's adapter (e.g. <c>"vue"</c>). A <c>Targets</c> string matches the consumer name
    /// or, as a family, its adapter (ADR 0022). Null when it is the same as <paramref name="targetName"/>.
    /// </param>
    public static FilterDecision Resolve(
        AttributeInfo? attributes,
        string fullTypeName,
        TargetConfig? target,
        string targetName,
        string? adapter = null)
    {
        adapter ??= targetName;

        // 1. Attribute exclude wins (target-matched OR empty-targets).
        if (attributes is not null && attributes.HasExclude && AppliesToTarget(attributes.ExcludeTargets, targetName, adapter))
        {
            return new FilterDecision
            {
                IsIncluded = false,
                Reason = "Attribute:ClientExclude",
                RenamedTo = ResolveRename(attributes, targetName, adapter),
            };
        }

        // 2. Attribute include overrides config excludes.
        if (attributes is not null && attributes.HasInclude && AppliesToTarget(attributes.IncludeTargets, targetName, adapter))
        {
            return new FilterDecision
            {
                IsIncluded = true,
                Reason = "Attribute:ClientInclude",
                RenamedTo = ResolveRename(attributes, targetName, adapter),
            };
        }

        // 3. Config exclude.
        if (target is not null)
        {
            foreach (var pattern in target.Exclude)
            {
                if (GlobMatcher.Matches(pattern, fullTypeName))
                {
                    return new FilterDecision
                    {
                        IsIncluded = false,
                        Reason = "Config:Exclude",
                        RenamedTo = ResolveRename(attributes, targetName, adapter),
                    };
                }
            }

            // 4. Config include set non-empty AND no match → excluded by default.
            if (target.Include.Count > 0)
            {
                var matched = false;
                foreach (var pattern in target.Include)
                {
                    if (GlobMatcher.Matches(pattern, fullTypeName))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    return new FilterDecision
                    {
                        IsIncluded = false,
                        Reason = "Config:NotInIncludeSet",
                        RenamedTo = ResolveRename(attributes, targetName, adapter),
                    };
                }

                // An entry without a wildcard that is the type's full name is an explicit include;
                // a glob is only the gate the type passes (#176). The reason tells them apart.
                var named = target.Include.Any(pattern => !pattern.Contains('*') && string.Equals(pattern, fullTypeName, StringComparison.Ordinal));
                return new FilterDecision
                {
                    IsIncluded = true,
                    Reason = named ? "Config:IncludeByName" : "Config:Include",
                    RenamedTo = ResolveRename(attributes, targetName, adapter),
                };
            }
        }

        // 5. Default: included.
        return new FilterDecision
        {
            IsIncluded = true,
            Reason = "Default",
            RenamedTo = ResolveRename(attributes, targetName, adapter),
        };
    }

    private static bool AppliesToTarget(IReadOnlyList<string> attributeTargets, string targetName, string adapter)
    {
        // Empty Targets means "all targets".
        if (attributeTargets.Count == 0)
            return true;

        foreach (var t in attributeTargets)
        {
            if (string.Equals(t, targetName, StringComparison.Ordinal) || string.Equals(t, adapter, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string? ResolveRename(AttributeInfo? attributes, string targetName, string adapter)
    {
        if (attributes is null)
            return null;

        // Most specific wins: a rename for this consumer, then for its adapter, then an untargeted one.
        return attributes.Renames.FirstOrDefault(r => r.Targets.Contains(targetName, StringComparer.Ordinal))?.NewName
            ?? attributes.Renames.FirstOrDefault(r => r.Targets.Contains(adapter, StringComparer.Ordinal))?.NewName
            ?? attributes.Renames.FirstOrDefault(r => r.Targets.Count == 0)?.NewName;
    }
}
