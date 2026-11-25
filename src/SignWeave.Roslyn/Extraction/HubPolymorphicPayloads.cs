using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Leaves out a hub method whose result, and a receiver event one of whose parameters, SignalR
/// writes otherwise than the declared union says (#67, ADR 0010 addendum), with SW3020.
/// </summary>
/// <remarks>
/// The JSON hub protocol writes a result and the arguments of an event as <c>object</c>, that is
/// with their runtime type (<c>NestedPolymorphismPremiseTests</c>). The serializer then takes the
/// nearest type at or above the runtime type that is polymorphic: for a variant of the declared
/// base that is the base, and the base's discriminator is written, as everywhere else. For a
/// variant that is polymorphic itself it is the variant, which writes no discriminator for a
/// value of its own type, and for a type below such a variant it is the variant, with the
/// variant's discriminator. The declared union describes neither. A member of a payload and an
/// element of a collection are declared types and are not affected; so is a parameter the hub
/// reads. The .NET client of SignalR 8 writes an argument with its runtime type as well; the
/// generated .NET hub client passes a polymorphic argument in a wrapper that writes it with its
/// declared type, so a parameter is not affected there either.
/// </remarks>
internal static class HubPolymorphicPayloads
{
    /// <param name="hub">The hub.</param>
    /// <param name="hubClass">The hub class's name, for the subject.</param>
    /// <param name="registry">The types.</param>
    /// <param name="warnings">Receives SW3020.</param>
    public static HubContract Apply(HubContract hub, string hubClass, TypeRegistry registry, ICollection<SignWeaveDiagnostic> warnings)
    {
        var serverMethods = hub.ServerMethods.Where(m => Keeps(m, m.ReturnType is { } result ? [result] : [], "result")).ToList();
        var receiverMethods = hub.ReceiverMethods.Where(m => Keeps(m, m.Parameters.Select(p => p.Type), "argument")).ToList();
        return serverMethods.Count == hub.ServerMethods.Count && receiverMethods.Count == hub.ReceiverMethods.Count
            ? hub
            : hub with { ServerMethods = serverMethods, ReceiverMethods = receiverMethods };

        bool Keeps(HubMethod method, IEnumerable<TypeRef> written, string what)
        {
            foreach (var type in written)
            {
                if (type is not NamedTypeRef named || Unlike(named.Target, registry) is not { } variants)
                    continue;

                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.HubPolymorphicByRuntimeType,
                    $"{hubClass}.{method.InvocationName ?? method.Name}",
                    $"The {what} of '{hubClass}.{method.InvocationName ?? method.Name}' is the polymorphic type '{named.Target.Value}', and SignalR writes it with its runtime type: "
                    + $"for {string.Join(", ", variants)} the nearest polymorphic type is not '{named.Target.Value}', so another discriminator, or none, is on the wire than its union has. "
                    + "It is left out of the client. Wrap the value in a type that holds it in a property, which is written with its declared type, or use SignalR's own API for it."));
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// The variants of the union of <paramref name="id"/> whose nearest polymorphic type at or
    /// above them is not <paramref name="id"/>; null where there is none, or no union.
    /// </summary>
    private static IReadOnlyList<string>? Unlike(TypeId id, TypeRegistry registry)
    {
        if (registry.DefinitionFor(new TypeId(id.Value + TypeGraphWalker.UnionIdSuffix)) is not UnionType union)
            return null;

        var unlike = union.Variants
            .Where(v => NearestPolymorphic(v.Target, registry) is { } nearest && nearest != id.Value)
            .Select(v => $"'{v.Target.Value}'")
            .ToList();
        return unlike.Count == 0 ? null : unlike;
    }

    private static string? NearestPolymorphic(TypeId id, TypeRegistry registry)
    {
        for (TypeId? current = id; current is { } at; current = (registry.DefinitionFor(at) as RecordType)?.BaseType)
        {
            if (registry.DefinitionFor(new TypeId(at.Value + TypeGraphWalker.UnionIdSuffix)) is UnionType)
                return at.Value;
        }

        return null;
    }
}
