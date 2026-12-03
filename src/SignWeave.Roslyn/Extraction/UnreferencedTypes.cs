using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Removes the types nothing emitted references (#176). The type graph is walked from every
/// action and hub method, before any filter is applied, so it also holds the types of what the
/// target leaves out: an excluded controller, action or hub method, a hub method that returns a
/// stream, a server-only parameter. A type stays when
/// <list type="bullet">
///   <item>an emitted operation or hub method references it, directly or through a type that stays
///   (a field, a type argument, a base type, the variants of a polymorphic base);</item>
///   <item>it is included explicitly for the target: <c>[ClientInclude]</c>, or an entry of the
///   target's <c>include</c> list that is its full name. Its recorded
///   <see cref="FilterDecision.Reason"/> says so. A glob that covers it does not keep it;</item>
///   <item>it is the body of a global arm (ADR 0032) and the target has an operation at all.</item>
/// </list>
/// A removed type leaves the model like an excluded one, so every type that is left carries the
/// decision that keeps it. The warnings the walk reported about a removed type go with it.
/// </summary>
/// <remarks>
/// Runs on the extracted operations and hub methods, not on their source symbols: what an
/// operation references is then exactly what the emitters will name, without a second copy of
/// the rules that leave a method or a parameter out.
/// </remarks>
internal static class UnreferencedTypes
{
    public static void Remove(
        TypeRegistry registry,
        string targetName,
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs,
        IEnumerable<TypeId> globalArmTypes,
        List<SignWeaveDiagnostic> diagnostics)
    {
        var types = registry.SnapshotOrdered();
        var byId = types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);

        rest = rest.ToList();
        // Without an operation no global arm exists, so its body references nothing.
        var hasOperations = rest.Any(r => r.Operations.Count > 0);

        var pending = new Queue<string>(
            TypeReferences.Of(rest, hubs)
                .Concat(hasOperations ? globalArmTypes : [])
                .Concat(types.Where(t => IsIncludedExplicitly(t, targetName)).Select(t => t.Id))
                .Select(id => id.Value));

        var kept = new HashSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            if (!byId.TryGetValue(id, out var type) || !kept.Add(id))
                continue;

            foreach (var referenced in TypeReferences.Of(type))
                pending.Enqueue(referenced.Value);

            // A polymorphic base is a record and a union of the same name (id + ":union"); a
            // reference names the record, and the emitters render the union with it.
            pending.Enqueue(id + TypeGraphWalker.UnionIdSuffix);
        }

        var removed = new HashSet<SignWeaveDiagnostic>(ReferenceEqualityComparer.Instance);
        foreach (var type in types.Where(t => !kept.Contains(t.Id.Value)))
            removed.UnionWith(registry.Remove(type.Id));

        if (removed.Count > 0)
            diagnostics.RemoveAll(removed.Contains);
    }

    // The reasons FilterResolver gives an explicit include (ADR 0004): the attribute, or an
    // include entry that is the type's full name. "Config:Include" is not one: a glob that
    // covers the type is the gate it passed, not a wish to have it.
    internal static bool IsIncludedExplicitly(TypeDefinition type, string targetName)
        => type.Filter.PerTarget.TryGetValue(targetName, out var decision)
           && decision.Reason is "Attribute:ClientInclude" or "Config:IncludeByName";
}

/// <summary>The named types a part of the model references.</summary>
internal static class TypeReferences
{
    /// <summary>What a type references itself: its base, its fields, its variants or its target.</summary>
    public static IEnumerable<TypeId> Of(TypeDefinition type)
    {
        switch (type)
        {
            case RecordType record:
                if (record.BaseType is { } baseId)
                    yield return baseId;
                foreach (var id in record.Fields.SelectMany(f => NamedTargets(f.Type)))
                    yield return id;
                if (record.AdditionalProperties is { } extra)
                {
                    foreach (var id in NamedTargets(extra.ValueType))
                        yield return id;
                }
                break;
            case UnionType union:
                foreach (var variant in union.Variants)
                    yield return variant.Target;
                break;
            case AliasType alias:
                foreach (var id in NamedTargets(alias.Target))
                    yield return id;
                break;
        }
    }

    /// <summary>
    /// Whether a parameter is one of the generated method: a path, a query or a header
    /// parameter (#240). No target sends a cookie parameter, so nothing emitted names its type.
    /// </summary>
    public static bool IsEmitted(RestParameter parameter)
        => parameter.Location is RestParameterLocation.Path or RestParameterLocation.Query or RestParameterLocation.Header;

    /// <summary>What the signatures of the operations and hub methods reference.</summary>
    public static IEnumerable<TypeId> Of(IEnumerable<RestResource> rest, IEnumerable<HubContract> hubs)
    {
        foreach (var operation in rest.SelectMany(r => r.Operations))
        {
            var emitted = operation.Parameters.Where(IsEmitted).ToList();
            var refs = emitted.Select(p => p.Type)
                .Concat(emitted.SelectMany(p => QueryMemberTypes(p.QueryMembers)))
                .Concat(operation.Body is { } body ? [body.Type] : [])
                .Concat(operation.Form?.Fields.SelectMany(f => QueryMemberTypes(f.Members).Prepend(f.Type)) ?? [])
                .Concat(operation.Responses.SelectMany(r => r.BodyTypes));
            foreach (var id in refs.SelectMany(NamedTargets))
                yield return id;
        }

        foreach (var method in hubs.SelectMany(h => h.ServerMethods.Concat(h.ReceiverMethods)))
        {
            var refs = method.Parameters.Select(p => p.Type)
                .Concat(method.ReturnType is { } returnType ? [returnType] : []);
            foreach (var id in refs.SelectMany(NamedTargets))
                yield return id;
        }
    }

    private static IEnumerable<TypeRef> QueryMemberTypes(IReadOnlyList<RestQueryMember>? members)
        => members?.SelectMany(m => QueryMemberTypes(m.Members).Prepend(m.Type)) ?? [];

    /// <summary>The named types a reference spells out: its target, type arguments and elements.</summary>
    public static IEnumerable<TypeId> NamedTargets(TypeRef typeRef) => typeRef switch
    {
        NamedTypeRef named => named.TypeArguments.SelectMany(NamedTargets).Prepend(named.Target),
        ArrayTypeRef array => NamedTargets(array.Element),
        ListTypeRef list => NamedTargets(list.Element),
        MapTypeRef map => NamedTargets(map.Key).Concat(NamedTargets(map.Value)),
        _ => [],
    };
}
