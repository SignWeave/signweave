using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.WireNaming;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Takes back a property's client name (#56) where one explicit wire name cannot be right: on a
/// type that is part of a hub payload and of a REST payload, when the hub's serializer gives the
/// member another wire name than the REST serializer does.
/// </summary>
/// <remarks>
/// A client that renames a member says its wire name explicitly (<c>[JsonPropertyName]</c>),
/// and an explicit name holds on every surface. Under <c>SnakeCaseLower</c> for REST and the
/// camelCase default for hubs, <c>FirstName</c> is <c>first_name</c> in a response and
/// <c>firstName</c> in a hub payload; without the rename each serializer's own policy gets
/// there, with it one of the two is wrong. So the rename is not applied on such a member, and
/// SW4004 says why. A type only hubs use is named with the hubs' policy (ADR 0036), and its
/// renamed members keep their rename.
/// </remarks>
internal static class HubPayloadRenames
{
    public static void Apply(TypeRegistry registry, IEnumerable<HubContract> hubs, SerializationContext serialization, ICollection<SignWeaveDiagnostic> warnings)
    {
        var (rest, signalR) = (serialization.Rest.PropertyNaming, serialization.SignalR.PropertyNaming);
        if (rest == signalR)
            return;

        var types = registry.SnapshotOrdered();
        if (!types.OfType<RecordType>().Any(r => r.Fields.Any(f => f.ClientName is not null)))
            return;

        var byId = types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);
        var inPayload = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<TypeRef>(hubs.SelectMany(h => h.ServerMethods.Concat(h.ReceiverMethods))
            .SelectMany(m => m.Parameters.Select(p => p.Type).Concat(m.ReturnType is { } result ? [result] : [])));
        while (pending.Count > 0)
        {
            switch (pending.Dequeue())
            {
                case NamedTypeRef named:
                    foreach (var argument in named.TypeArguments)
                        pending.Enqueue(argument);
                    Visit(named.Target.Value);
                    break;
                case ArrayTypeRef array:
                    pending.Enqueue(array.Element);
                    break;
                case ListTypeRef list:
                    pending.Enqueue(list.Element);
                    break;
                case MapTypeRef map:
                    pending.Enqueue(map.Value);
                    break;
            }
        }

        // A record only hubs use is named with the hubs' policy (ADR 0036), so its explicit name is right.
        foreach (var record in types.OfType<RecordType>().Where(r => inPayload.Contains(r.Id.Value) && r.Surfaces != JsonSurfaces.Hubs))
        {
            var fields = record.Fields.Select(field =>
            {
                if (field.ClientName is null || field.WireName is not null)
                    return field;
                var (inRest, inHub) = (JsonNaming.Apply(field.Name, rest), JsonNaming.Apply(field.Name, signalR));
                if (inRest == inHub)
                    return field;

                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.PropertyRenameNotApplied,
                    $"{record.Id.Value}.{field.Name}",
                    $"[ClientRename(\"{field.ClientName}\")] is not applied: the type is part of a hub payload, and the member's wire name is '{inRest}' "
                    + $"for REST and '{inHub}' for hubs. A renamed member says its wire name explicitly, which can be right for one of the two only. "
                    + $"The member keeps the name '{field.Name}'. Give it one wire name with [JsonPropertyName], or configure both serializers alike."));
                return field with { ClientName = null };
            }).ToList();

            if (!fields.SequenceEqual(record.Fields))
                registry.Register(record with { Fields = fields });
        }

        // A type in a payload brings its base, its variants and the types of its fields.
        void Visit(string id)
        {
            foreach (var candidate in new[] { id, id + ":union" })
            {
                if (!byId.TryGetValue(candidate, out var type) || !inPayload.Add(candidate))
                    continue;

                switch (type)
                {
                    case RecordType record:
                        foreach (var field in record.Fields)
                            pending.Enqueue(field.Type);
                        if (record.BaseType is { } baseType)
                            Visit(baseType.Value);
                        if (record.AdditionalProperties is { } extra)
                            pending.Enqueue(extra.ValueType);
                        break;
                    case UnionType union:
                        foreach (var variant in union.Variants)
                            Visit(variant.Target.Value);
                        break;
                    case AliasType alias:
                        pending.Enqueue(alias.Target);
                        break;
                }
            }
        }
    }
}
