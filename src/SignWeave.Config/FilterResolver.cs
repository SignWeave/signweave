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
    /// <param name="targetName">The target's short name (e.g. <c>"typescript"</c>, <c>"dotnet"</c>).</param>
    public static FilterDecision Resolve(
        AttributeInfo? attributes,
        string fullTypeName,
        TargetConfig? target,
        string targetName)
    {
        // 1. Attribute exclude wins (target-matched OR empty-targets).
        if (attributes is not null && attributes.HasExclude && AppliesToTarget(attributes.ExcludeTargets, targetName))
        {
            return new FilterDecision
            {
                IsIncluded = false,
                Reason = "Attribute:ClientExclude",
                RenamedTo = ResolveRename(attributes, targetName),
            };
        }

        // 2. Attribute include overrides config excludes.
        if (attributes is not null && attributes.HasInclude && AppliesToTarget(attributes.IncludeTargets, targetName))
        {
            return new FilterDecision
            {
                IsIncluded = true,
                Reason = "Attribute:ClientInclude",
                RenamedTo = ResolveRename(attributes, targetName),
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
                        RenamedTo = ResolveRename(attributes, targetName),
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
                        RenamedTo = ResolveRename(attributes, targetName),
                    };
                }

                return new FilterDecision
                {
                    IsIncluded = true,
                    Reason = "Config:Include",
                    RenamedTo = ResolveRename(attributes, targetName),
                };
            }
        }

        // 5. Default: included.
        return new FilterDecision
        {
            IsIncluded = true,
            Reason = "Default",
            RenamedTo = ResolveRename(attributes, targetName),
        };
    }

    private static bool AppliesToTarget(IReadOnlyList<string> attributeTargets, string targetName)
    {
        // Empty Targets means "all targets".
        if (attributeTargets.Count == 0)
            return true;

        foreach (var t in attributeTargets)
        {
            if (string.Equals(t, targetName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string? ResolveRename(AttributeInfo? attributes, string targetName)
    {
        if (attributes is null)
            return null;

        // Target-specific rename wins.
        foreach (var rename in attributes.Renames)
        {
            if (rename.Targets.Count > 0 && rename.Targets.Contains(targetName, StringComparer.Ordinal))
                return rename.NewName;
        }

        // Fall back to untargeted rename.
        foreach (var rename in attributes.Renames)
        {
            if (rename.Targets.Count == 0)
                return rename.NewName;
        }

        return null;
    }
}
