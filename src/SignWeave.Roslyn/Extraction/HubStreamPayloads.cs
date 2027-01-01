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
            if (!written.TryGetValue(name, out var types) || types.Select(t => Find(t, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), around: [])).FirstOrDefault(p => p is not null) is not { } path)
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

    /// <summary>Where in <paramref name="type"/> an async stream is, as a path; null where there is none.</summary>
    private static string? Find(ITypeSymbol type, HashSet<ITypeSymbol> seen, IReadOnlyList<INamedTypeSymbol> around)
    {
        if (!seen.Add(type))
            return null;

        if (type is INamedTypeSymbol stream && (Is(stream) || stream.AllInterfaces.Any(Is)))
            return type.ToDisplayString();

        switch (type)
        {
            case IArrayTypeSymbol array:
                return Find(array.ElementType, seen, around);

            case INamedTypeSymbol named:
                // Of a type that grows, the members are those the walk is inside of already; only
                // what was added, a type argument, is new (#467).
                var grows = EndlessGenerics.Grows(named, around);
                around = [.. around, named];

                // A collection's elements, a dictionary's values, a type argument of a generic record.
                foreach (var argument in named.TypeArguments)
                {
                    if (Find(argument, seen, around) is { } inArgument)
                        return inArgument;
                }

                // The members the serializer writes, of a type of the source (a framework type is
                // written by a converter of its own, or not at all).
                if (!grows && named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.ContainingNamespace.ToDisplayString().StartsWith("System", StringComparison.Ordinal))
                {
                    for (INamedTypeSymbol? current = named; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
                    {
                        foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
                        {
                            if (property is { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false }
                                && JsonMemberAccess.Of(property, named).IsWritten
                                && Find(property.Type, seen, around) is { } inMember)
                            {
                                return inMember == property.Type.ToDisplayString() ? $"{current.ToDisplayString()}.{property.Name}" : inMember;
                            }
                        }
                    }
                }

                return null;

            default:
                return null;
        }

        static bool Is(INamedTypeSymbol t) => t.IsGenericType && t.OriginalDefinition.ToDisplayString() == AsyncEnumerable;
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
