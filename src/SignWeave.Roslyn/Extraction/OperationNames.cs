using System.Globalization;
using System.Text;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Names the operations of overloaded actions (#58, ADR 0028). C# tells overloads apart by their
/// parameters and MVC by their routes; a client method has neither, so each overload gets a
/// name of its own, derived from what distinguishes its route.
/// </summary>
/// <remarks>
/// The rule, for the actions of one controller that share a method name:
/// <list type="number">
///   <item>An action that is the only one with its name keeps it. So does an action with
///   <c>[ClientRename]</c>, which is not an overload of that name any more.</item>
///   <item>The others get the method name and a suffix. The first of these that gives every
///   overload another name is used for all of them:
///     <list type="bullet">
///       <item>the last literal segment of the route that not all of them have
///       (<c>QueryFast</c>, <c>QuerySlow</c>);</item>
///       <item>the HTTP method (<c>UpdatePut</c>, <c>UpdatePatch</c>);</item>
///       <item>the placeholders that not all of them have (<c>GetById</c>);</item>
///       <item>the segment and the placeholders together, then with the HTTP method in front.</item>
///     </list>
///   An overload whose route has nothing the others lack gets no suffix and so keeps the
///   method name (<c>Get</c> next to <c>GetById</c>). The suffix stands before a trailing
///   <c>Async</c> of the method name (<c>LoadByIdAsync</c>, #228).</item>
///   <item>Where none of that tells them apart, or where one of the names is the name of
///   another operation of the controller, they are numbered in the order of their routes
///   (<c>Find1</c>, <c>Find2</c>). No other suffix is tried in the second case: an existing
///   name would silently move to another action, so the caller is told.</item>
/// </list>
/// A name never depends on the order of the declarations.
/// </remarks>
internal static class OperationNames
{
    /// <summary>An action that becomes an operation.</summary>
    /// <param name="MethodName">The C# method's name.</param>
    /// <param name="Renamed">The name <c>[ClientRename]</c> gives it; null without one.</param>
    /// <param name="Method">The HTTP method.</param>
    /// <param name="Route">The whole route template: the controller's prefix and the action's.</param>
    /// <param name="Signature">The C# parameter types, to order what the route does not.</param>
    public sealed record Action(string MethodName, string? Renamed, RestMethod Method, string Route, string Signature);

    /// <summary>
    /// Overloads that are numbered because a name their routes give them is the name of
    /// another operation.
    /// </summary>
    /// <param name="MethodName">The overloads' C# name.</param>
    /// <param name="Members">The indexes of the overloads.</param>
    /// <param name="Taken">The names their routes give them that another operation has.</param>
    public sealed record Numbered(string MethodName, IReadOnlyList<int> Members, IReadOnlyList<string> Taken);

    /// <summary>The operation name of each action, in the order given, and the overloads that were numbered for a taken name.</summary>
    public static (IReadOnlyList<string> Names, IReadOnlyList<Numbered> Numbered) Resolve(IReadOnlyList<Action> actions)
    {
        var names = actions.Select(a => a.Renamed ?? a.MethodName).ToArray();
        var numbered = new List<Numbered>();
        var overloads = Enumerable.Range(0, actions.Count)
            .Where(i => actions[i].Renamed is null)
            .GroupBy(i => actions[i].MethodName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.Ordinal);

        foreach (var group in overloads)
        {
            var members = group.ToList();
            var taken = Enumerable.Range(0, actions.Count).Except(members).Select(i => Key(names[i])).ToHashSet(StringComparer.Ordinal);
            var (derived, collisions) = Derive(group.Key, members.Select(i => actions[i]).ToList(), taken);
            for (var m = 0; m < members.Count; m++)
                names[members[m]] = derived[m];
            if (collisions.Count > 0)
                numbered.Add(new Numbered(group.Key, members, collisions));
        }
        return (names, numbered);
    }

    /// <summary>
    /// What two operation names must differ in: TypeScript writes a method's first letter in
    /// lower case.
    /// </summary>
    public static string Key(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static (List<string> Names, List<string> Taken) Derive(string name, IReadOnlyList<Action> overloads, HashSet<string> taken)
    {
        var routes = overloads.Select(a => Segments(a.Route)).ToList();
        var literals = Distinguishing(routes.Select(r => r.Literals).ToList()).Select(own => own.Count == 0 ? "" : Pascal(own[^1])).ToList();
        var placeholders = Distinguishing(routes.Select(r => r.Placeholders).ToList())
            .Select(own => own.Count == 0 ? "" : "By" + string.Join("And", own.Select(Pascal)))
            .ToList();
        var verbs = overloads.Select(a => a.Method.ToString()).ToList();

        Func<int, string>[] suffixes =
        [
            i => literals[i],
            i => verbs[i],
            i => placeholders[i],
            i => literals[i] + placeholders[i],
            i => verbs[i] + literals[i] + placeholders[i],
        ];
        var collisions = new List<string>();
        foreach (var suffix in suffixes)
        {
            var candidates = Enumerable.Range(0, overloads.Count).Select(i => WithSuffix(name, suffix(i))).ToList();
            var keys = candidates.Select(Key).ToList();
            if (keys.Distinct(StringComparer.Ordinal).Count() != keys.Count)
                continue;

            // The names the routes give. One that another operation has is not worked around
            // with the next suffix: that would hand an existing name to another action
            // without a word. The overloads are numbered, and the caller says so.
            collisions = candidates.Where(candidate => taken.Contains(Key(candidate))).ToList();
            if (collisions.Count == 0)
                return (candidates, collisions);
            break;
        }

        // Numbered, in an order the declarations have no part in until nothing else is left.
        var order = Enumerable.Range(0, overloads.Count)
            .OrderBy(i => overloads[i].Route, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => overloads[i].Method)
            .ThenBy(i => overloads[i].Signature, StringComparer.Ordinal)
            .ToList();
        var numbered = new string[overloads.Count];
        var number = 0;
        foreach (var i in order)
        {
            do
            {
                number++;
                numbered[i] = WithSuffix(name, number.ToString(CultureInfo.InvariantCulture));
            }
            while (taken.Contains(Key(numbered[i])));
        }
        return ([.. numbered], collisions);
    }

    /// <summary>
    /// The method name with the suffix, which stands before a trailing <c>Async</c> (#228):
    /// <c>LoadAsync</c> at <c>{id}</c> is <c>LoadByIdAsync</c>. A suffix that starts with the
    /// name is the name already: <c>Export</c> at <c>export-csv</c> is <c>ExportCsv</c>, not
    /// <c>ExportExportCsv</c>.
    /// </summary>
    private static string WithSuffix(string name, string suffix)
    {
        const string Async = "Async";
        var isAsync = name.Length > Async.Length && name.EndsWith(Async, StringComparison.Ordinal);
        var stem = isAsync ? name[..^Async.Length] : name;
        var named = suffix.StartsWith(stem, StringComparison.OrdinalIgnoreCase) ? stem + suffix[stem.Length..] : stem + suffix;
        return isAsync ? named + Async : named;
    }

    /// <summary>The literal segments and the placeholder names of a route, in order.</summary>
    private static (List<string> Literals, List<string> Placeholders) Segments(string route)
    {
        var literals = new List<string>();
        var placeholders = new List<string>();
        foreach (var segment in route.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = RouteTemplate.Parse(segment);
            if (parts.All(part => part.ParameterName is null))
                literals.Add(segment);
            placeholders.AddRange(parts.Where(part => part.ParameterName is not null).Select(part => part.ParameterName!));
        }
        return (literals, placeholders);
    }

    /// <summary>For each list, its entries that not every list has, compared without regard to case.</summary>
    private static List<List<string>> Distinguishing(IReadOnlyList<List<string>> lists)
    {
        var shared = lists.Skip(1).Aggregate(
            new HashSet<string>(lists[0], StringComparer.OrdinalIgnoreCase),
            (all, list) =>
            {
                all.IntersectWith(list);
                return all;
            });
        return lists.Select(list => list.Where(entry => !shared.Contains(entry)).ToList()).ToList();
    }

    /// <summary>
    /// <c>export-csv</c> as <c>ExportCsv</c>: the letters and digits, each run starting in upper
    /// case. Every letter an identifier may have counts, not only the ASCII ones:
    /// <c>übersicht</c> is <c>Übersicht</c>.
    /// </summary>
    private static string Pascal(string text)
    {
        var sb = new StringBuilder();
        var start = true;
        foreach (var c in text)
        {
            if (!char.IsLetter(c) && !char.IsDigit(c))
            {
                start = true;
                continue;
            }
            sb.Append(start ? char.ToUpperInvariant(c) : c);
            start = false;
        }
        return sb.ToString();
    }
}
