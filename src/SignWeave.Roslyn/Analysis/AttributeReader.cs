using Microsoft.CodeAnalysis;
using SignWeave.Config;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Reads SignWeave filter attributes (<c>[ClientInclude]</c>, <c>[ClientExclude]</c>,
/// <c>[ClientRename]</c>) from an <see cref="ISymbol"/> and produces a target-agnostic
/// <see cref="AttributeInfo"/> for the <see cref="FilterResolver"/> to consume.
/// </summary>
internal static class AttributeReader
{
    private const string IncludeAttributeFullName = "SignWeave.ClientIncludeAttribute";
    private const string ExcludeAttributeFullName = "SignWeave.ClientExcludeAttribute";
    private const string RenameAttributeFullName = "SignWeave.ClientRenameAttribute";

    /// <summary>
    /// Returns attribute facts if the symbol carries any SignWeave attributes, otherwise <c>null</c>.
    /// </summary>
    public static AttributeInfo? Read(ISymbol symbol)
    {
        bool hasInclude = false, hasExclude = false;
        List<string>? includeTargets = null;
        List<string>? excludeTargets = null;
        List<RenameSpec>? renames = null;

        foreach (var attr in symbol.GetAttributes())
        {
            var name = attr.AttributeClass?.ToDisplayString();
            if (name is null)
                continue;

            switch (name)
            {
                case IncludeAttributeFullName:
                    hasInclude = true;
                    AppendTargets(ref includeTargets, attr);
                    break;
                case ExcludeAttributeFullName:
                    hasExclude = true;
                    AppendTargets(ref excludeTargets, attr);
                    break;
                case RenameAttributeFullName:
                    var rename = ReadRename(attr);
                    if (rename is not null)
                    {
                        renames ??= new List<RenameSpec>();
                        renames.Add(rename);
                    }
                    break;
            }
        }

        if (!hasInclude && !hasExclude && renames is null)
            return null;

        return new AttributeInfo
        {
            HasInclude = hasInclude,
            IncludeTargets = includeTargets ?? [],
            HasExclude = hasExclude,
            ExcludeTargets = excludeTargets ?? [],
            Renames = renames ?? [],
        };
    }

    private static void AppendTargets(ref List<string>? targets, AttributeData attr)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key != "Targets")
                continue;
            if (named.Value.Kind != TypedConstantKind.Array)
                continue;

            foreach (var element in named.Value.Values)
            {
                if (element.Value is string s && !string.IsNullOrEmpty(s))
                {
                    targets ??= new List<string>();
                    targets.Add(s);
                }
            }
        }
    }

    private static RenameSpec? ReadRename(AttributeData attr)
    {
        // Positional arg 0 is the new name.
        if (attr.ConstructorArguments.Length < 1)
            return null;

        if (attr.ConstructorArguments[0].Value is not string newName || string.IsNullOrEmpty(newName))
            return null;

        List<string>? renameTargets = null;
        AppendTargets(ref renameTargets, attr);

        return new RenameSpec(newName, renameTargets ?? []);
    }
}
