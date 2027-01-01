using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Leaves out a hub method whose result, and a receiver event one of whose arguments, contains an
/// <c>IAsyncEnumerable&lt;T&gt;</c> (#175), with SW3021.
/// </summary>
/// <remarks>
/// The JSON hub protocol serializes synchronously, and System.Text.Json writes an
/// <c>IAsyncEnumerable&lt;T&gt;</c> only when it serializes asynchronously: the hub throws, and
/// closes the connection, for a member of a result, an element of one, an argument of an event
/// and a member of one (<c>HubStreamPayloadPremiseTests</c>). A result that is a stream itself is
/// SignalR's streaming and SW3002. Where the server reads such a member (a parameter of a hub
/// method, a request body) or a controller writes it (asynchronously), it is a list on the wire
/// and stays one.
/// </remarks>
internal static class HubStreamPayloads
{
    private const string AsyncEnumerable = "System.Collections.Generic.IAsyncEnumerable<T>";

    public static HubContract Apply(HubContract hub, HubDiscovery discovery, ICollection<SignWeaveDiagnostic> warnings)
    {
        var hubClass = discovery.HubClass.Name;

        // What SignalR writes: the result of a hub method, the arguments of an event.
        var results = HubExtractor.InvocableMethods(discovery.HubClass)
            .GroupBy(HubExtractor.InvocationName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(m => UnwrapTask(m.ReturnType)).OfType<ITypeSymbol>().ToList(), StringComparer.Ordinal);
        var arguments = (discovery.ReceiverInterface is null ? [] : HubExtractor.ReceiverMethods(discovery.ReceiverInterface))
            .Select(m => (Name: HubExtractor.InvocationName(m), Types: m.Parameters.Select(p => p.Type).ToList()))
            .Concat(HubExtractor.DeclaredEvents(discovery.HubClass).Select(e => (Name: e.EventName, Types: e.ArgumentTypes.ToList())))
            .GroupBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(e => e.Types).ToList(), StringComparer.Ordinal);

        var serverMethods = hub.ServerMethods.Where(m => Keeps(m, results, "result")).ToList();
        var receiverMethods = hub.ReceiverMethods.Where(m => Keeps(m, arguments, "argument")).ToList();
        return serverMethods.Count == hub.ServerMethods.Count && receiverMethods.Count == hub.ReceiverMethods.Count
            ? hub
            : hub with { ServerMethods = serverMethods, ReceiverMethods = receiverMethods };

        bool Keeps(HubMethod method, IReadOnlyDictionary<string, List<ITypeSymbol>> written, string what)
        {
            var name = method.InvocationName ?? method.Name;
            if (!written.TryGetValue(name, out var types) || types.Select(Find).FirstOrDefault(p => p is not null) is not { } path)
                return true;

            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.HubAsyncStreamInPayload,
                $"{hubClass}.{name}",
                $"The {what} of '{hubClass}.{name}' contains an IAsyncEnumerable<T> ({path}). The JSON hub protocol serializes synchronously, which System.Text.Json "
                + "cannot do for an async stream: the hub throws and closes the connection, so nothing arrives. It is left out of the client. "
                + "Send the items as a list (ToListAsync), or stream them from a hub method that returns IAsyncEnumerable<T> itself."));
            return false;
        }
    }

    /// <summary>Where in <paramref name="payload"/> an async stream is, as a path; null where there is none.</summary>
    /// <remarks>
    /// The members are those of the definition, and each definition's are searched once: another
    /// construction of it has the same ones, except for what its type arguments put there, and
    /// those are searched for each. So <c>class Grow&lt;T&gt; { Grow&lt;List&lt;T&gt;&gt;? Next { get; set; } }</c>
    /// has an end (#467). The search keeps a list of its own instead of calling itself: a payload
    /// can lead through more types than the call stack holds.
    /// </remarks>
    private static string? Find(ITypeSymbol payload)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var definitions = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        // A type, and the member it is the type of. The next one is the last in the list, so the
        // parts of a type are added from the last to the first.
        var open = new Stack<(ITypeSymbol Type, string? Member)>([(payload, null)]);
        while (open.TryPop(out var next))
        {
            if (!seen.Add(next.Type))
                continue;
            if (next.Type is IArrayTypeSymbol array)
                open.Push((array.ElementType, null));
            if (next.Type is not INamedTypeSymbol named)
                continue;
            if (Is(named) || named.AllInterfaces.Any(Is))
                return next.Member ?? named.ToDisplayString();

            // The members the serializer writes, of a type of the source (a framework type is
            // written by a converter of its own, or not at all).
            if (named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.ContainingNamespace.ToDisplayString().StartsWith("System", StringComparison.Ordinal))
            {
                if (definitions.Add(named.OriginalDefinition))
                {
                    foreach (var (type, member) in WrittenMembers(named.OriginalDefinition).Reverse())
                        open.Push((type, member));
                }

                // The type arguments of a class it is declared in (Paging<T>.Items), where a member is of that type.
                foreach (var (parameter, argument) in OuterArguments(named))
                {
                    if (Writes(named.OriginalDefinition, parameter, []))
                        open.Push((argument, null));
                }
            }

            // A collection's elements, a dictionary's values, a type argument of a generic record.
            foreach (var argument in Enumerable.Reverse(named.TypeArguments))
                open.Push((argument, null));
        }
        return null;

        static bool Is(INamedTypeSymbol t) => t.IsGenericType && t.OriginalDefinition.ToDisplayString() == AsyncEnumerable;
    }

    /// <summary>The types of the members the serializer writes, its own before those of its bases.</summary>
    private static IEnumerable<(ITypeSymbol Type, string Member)> WrittenMembers(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property is { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false } && JsonMemberAccess.Of(property, type).IsWritten)
                    yield return (property.Type, $"{current.ToDisplayString()}.{property.Name}");
            }
        }
    }

    /// <summary>
    /// Whether a member the serializer writes is of the type <paramref name="parameter"/>, which an
    /// outer class of <paramref name="definition"/> declares, or has it as a type argument. That
    /// another type of the outer class is named there is not enough: in
    /// <c>Crud&lt;T&gt;.Change { ChangeKind Kind }</c> the enum has no <c>T</c> in it.
    /// </summary>
    private static bool Writes(INamedTypeSymbol definition, ITypeParameterSymbol parameter, HashSet<(INamedTypeSymbol, ITypeParameterSymbol)> asked)
    {
        return asked.Add((definition, parameter)) && WrittenMembers(definition).SelectMany(m => Parts(m.Type)).Any(part =>
            SymbolEqualityComparer.Default.Equals(part, parameter)
            || (part is INamedTypeSymbol { ContainingType: not null } nested && OuterArguments(nested).Any(outer =>
                EndlessGenerics.WithParts(outer.Argument).Contains(parameter, SymbolEqualityComparer.Default)
                && Writes(nested.OriginalDefinition, outer.Parameter, asked))));

        static IEnumerable<ITypeSymbol> Parts(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => Parts(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.SelectMany(Parts).Prepend(named),
            _ => [type],
        };
    }

    private static IEnumerable<(ITypeParameterSymbol Parameter, ITypeSymbol Argument)> OuterArguments(INamedTypeSymbol type)
    {
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            foreach (var pair in outer.OriginalDefinition.TypeParameters.Zip(outer.TypeArguments))
                yield return pair;
        }
    }

    private static ITypeSymbol? UnwrapTask(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
            return type;

        return named.OriginalDefinition.ToDisplayString() switch
        {
            "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>" => named.TypeArguments[0],
            "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask" => null,
            _ => named.SpecialType == SpecialType.System_Void ? null : type,
        };
    }
}
