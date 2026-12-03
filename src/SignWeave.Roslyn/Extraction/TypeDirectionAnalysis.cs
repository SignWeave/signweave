using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Says in which directions each type of the model is used (ADR 0033), sets
/// <see cref="TypeDefinition.Directions"/>, and removes what crosses the wire in no direction.
/// <list type="bullet">
///   <item><b>Sent:</b> what a request body, a path or query parameter (a query object and its
///   members included), a form member or a parameter of a hub method the client invokes
///   references.</item>
///   <item><b>Received:</b> what a response body of any arm, the result of a hub method or a
///   parameter of a receiver event references.</item>
///   <item>A type gives its directions to the types it references: through a field the server
///   reads for <see cref="TypeDirections.Sent"/>, through one it writes for
///   <see cref="TypeDirections.Received"/>; a polymorphic base to its variants.</item>
///   <item>A derived record does not make its base sent or received: no position names the
///   base. The base's fields are the record's, though, so the types they reference get the
///   record's directions, and the base stays in the model without a direction of its own.</item>
///   <item>A type nothing references is in the model because it is included explicitly. Nothing
///   says how the client uses it, so it is taken as used in both directions.</item>
/// </list>
/// What is left without a direction and is no base of a record that has one is referenced only
/// through a field that does not cross the wire where its record is used. It is removed like an
/// unreferenced type (#176), and so is every field that crosses the wire in no direction its
/// record is used in: no shape has it.
/// </summary>
/// <remarks>
/// Runs on the extracted operations and hub methods, like <see cref="UnreferencedTypes"/>: what
/// the target leaves out gives no direction. It also completes
/// <see cref="FieldShape.IsReadByServer"/> for query objects: the type graph is walked with the
/// serializer's rules, and model binding reads some members the serializer does not.
/// </remarks>
internal static class TypeDirectionAnalysis
{
    public static void Apply(
        TypeRegistry registry,
        string targetName,
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs,
        IEnumerable<TypeId> globalArmTypes,
        List<SignWeaveDiagnostic> diagnostics)
    {
        rest = rest.ToList();
        hubs = hubs.ToList();

        var (marked, sentAsMembers) = MarkQueryMembers(registry.SnapshotOrdered(), rest);
        var types = ApplyBinding(marked, sentAsMembers, registry, rest, hubs);
        var byId = types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);
        var pass = new Pass(byId);

        foreach (var operation in rest.SelectMany(r => r.Operations))
        {
            var emitted = operation.Parameters.Where(TypeReferences.IsEmitted).ToList();
            var sent = emitted.Select(p => p.Type)
                .Concat(emitted.SelectMany(p => QueryMemberTypes(p.QueryMembers)))
                .Concat(operation.Body is { } body ? [body.Type] : [])
                .Concat(operation.Form?.Fields.SelectMany(f => QueryMemberTypes(f.Members).Prepend(f.Type)) ?? []);
            pass.Seed(sent, TypeDirections.Sent);
            pass.Seed(operation.Responses.SelectMany(r => r.BodyTypes), TypeDirections.Received);
        }

        // The body of a global arm is a response body even where every operation declares the
        // status itself; without an operation there is no arm.
        if (rest.Any(r => r.Operations.Count > 0))
            pass.Seed(globalArmTypes.Select(id => (TypeRef)new NamedTypeRef { Target = id }), TypeDirections.Received);

        foreach (var hub in hubs)
        {
            foreach (var method in hub.ServerMethods)
            {
                pass.Seed(method.Parameters.Select(p => p.Type), TypeDirections.Sent);
                pass.Seed(method.ReturnType is { } result ? [result] : [], TypeDirections.Received);
            }

            foreach (var method in hub.ReceiverMethods)
            {
                pass.Seed(method.Parameters.Select(p => p.Type), TypeDirections.Received);
                // What a receiver event returns goes back to the server.
                pass.Seed(method.ReturnType is { } result ? [result] : [], TypeDirections.Sent);
            }
        }

        pass.Run();

        foreach (var type in types.Where(t => pass.Fields(t.Id) == TypeDirections.None && UnreferencedTypes.IsIncludedExplicitly(t, targetName)))
        {
            pass.Mark(type.Id.Value, TypeDirections.Sent, asBase: false);
            pass.Mark(type.Id.Value, TypeDirections.Received, asBase: false);
        }

        pass.Run();

        var removed = new HashSet<SignWeaveDiagnostic>(ReferenceEqualityComparer.Instance);
        foreach (var type in types)
        {
            // The directions the type's fields cross the wire in: its own and, for a base, those
            // of the records derived from it.
            var crossed = pass.Fields(type.Id);
            if (crossed == TypeDirections.None)
            {
                removed.UnionWith(registry.Remove(type.Id));
                continue;
            }

            registry.Register(type is RecordType record
                ? record with { Directions = pass.Of(type.Id), Fields = record.Fields.Where(f => Crosses(f, crossed)).ToList() }
                : type with { Directions = pass.Of(type.Id) });
        }

        if (removed.Count > 0)
            diagnostics.RemoveAll(removed.Contains);
    }

    private static bool Crosses(FieldShape field, TypeDirections directions) => directions switch
    {
        TypeDirections.Sent => field.IsReadByServer,
        TypeDirections.Received => field.IsWrittenByServer,
        _ => true,
    };

    /// <summary>
    /// What model binding says about the members of the records it binds (#242,
    /// <see cref="TypeRegistry.BindingRequired"/>), which the walk of the type graph did not
    /// know: it reads a type as the serializer does.
    /// <list type="bullet">
    ///   <item>A member with <c>[BindRequired]</c> is explicitly required.</item>
    ///   <item>An explicitly required member that is nullable has no null: a client cannot send
    ///   one in a query.</item>
    ///   <item>A member with <c>[BindNever]</c>, or one that a query object or a form object leaves
    ///   out, is not read by the server. That holds only where no operation sends the member
    ///   (#294): one query object may leave out what another one sends. Nor does it hold where the
    ///   record is also sent as JSON, where the serializer reads the member whatever the
    ///   attribute says.</item>
    ///   <item>An object its initializer creates is required where the server demands a key
    ///   inside it (#294). That holds only where no hub uses the record: SignalR does not refuse
    ///   such an argument.</item>
    /// </list>
    /// A record that is a query object in one operation and a JSON body in another has one
    /// field for both: the stricter statement holds.
    /// </summary>
    /// <param name="types">The types of the model.</param>
    /// <param name="sentAsMembers">The members some query object or form object sends, as (record, field).</param>
    /// <param name="registry">The types of the model, with what model binding says about them.</param>
    /// <param name="rest">The operations.</param>
    /// <param name="hubs">The hubs.</param>
    private static IReadOnlyList<TypeDefinition> ApplyBinding(
        IReadOnlyList<TypeDefinition> types, IReadOnlySet<(string Record, string Field)> sentAsMembers, TypeRegistry registry,
        IEnumerable<RestResource> rest, IEnumerable<HubContract> hubs)
    {
        if (registry.BindingRequired.Count == 0 && registry.BoundNotNull.Count == 0 && registry.NeverBound.Count == 0 && registry.BoundDefault.Count == 0
            && registry.KeyDemanded.Count == 0)
        {
            return types;
        }

        var json = JsonPayloads(types, rest, hubs);
        var inHubs = HubPayloads(types, hubs);

        FieldShape Apply(RecordType record, FieldShape field)
        {
            var key = (record.Id.Value, field.Name);
            var onlyBound = (json.Fields(record.Id) & TypeDirections.Sent) == 0;
            if (registry.BindingRequired.Contains(key))
                field = field with { IsRequired = true, IsExplicitlyRequired = true };
            else if (registry.BoundDefault.Contains(key) && onlyBound)
                // The binder leaves a missing value at its default (#262). Where the record is a
                // JSON payload as well, the serializer's statement holds for every use.
                field = field with { IsRequired = false, IsExplicitlyRequired = false };
            // The server refuses a request without any key under the object its initializer
            // creates (#294). Where the record is a JSON payload as well, the stricter statement
            // holds. A hub argument is not refused, so where a hub uses the record it stays as it is.
            if (registry.KeyDemanded.Contains(key) && inHubs.Fields(record.Id) == TypeDirections.None)
                field = field with { IsRequired = true };
            if (registry.BoundNotNull.Contains(key))
                field = field with { IsNullable = false };
            // A member one object leaves out and another one sends is read by the server (#294).
            if (registry.NeverBound.Contains(key) && onlyBound && !sentAsMembers.Contains(key))
                field = field with { IsReadByServer = false };
            return field;
        }

        return types
            .Select(type => type is RecordType record ? record with { Fields = record.Fields.Select(f => Apply(record, f)).ToList() } : type)
            .ToList();
    }

    /// <summary>The records a JSON payload of the client names, a body or an argument of a hub method, and what they reference.</summary>
    private static Pass JsonPayloads(IReadOnlyList<TypeDefinition> types, IEnumerable<RestResource> rest, IEnumerable<HubContract> hubs)
    {
        var json = new Pass(types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal));
        json.Seed(rest.SelectMany(r => r.Operations).Select(o => o.Body?.Type).OfType<TypeRef>(), TypeDirections.Sent);
        json.Seed(hubs.SelectMany(h => h.ServerMethods).SelectMany(m => m.Parameters).Select(p => p.Type), TypeDirections.Sent);
        json.Seed(hubs.SelectMany(h => h.ReceiverMethods).Select(m => m.ReturnType).OfType<TypeRef>(), TypeDirections.Sent);
        json.Run();
        return json;
    }

    /// <summary>The records a hub sends or receives in any position, and what they reference.</summary>
    private static Pass HubPayloads(IReadOnlyList<TypeDefinition> types, IEnumerable<HubContract> hubs)
    {
        var used = new Pass(types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal));
        foreach (var method in hubs.SelectMany(h => h.ServerMethods.Concat(h.ReceiverMethods)))
        {
            used.Seed(method.Parameters.Select(p => p.Type), TypeDirections.Sent);
            used.Seed(method.ReturnType is { } result ? [result] : [], TypeDirections.Sent);
        }
        used.Run();
        return used;
    }

    /// <summary>
    /// The form fields that are optional because form binding leaves a missing value at its
    /// default (#262, <see cref="TypeRegistry.FormFieldDefaults"/>) are required after all where
    /// their DTO is a JSON payload as well: one statement per type, the serializer's.
    /// </summary>
    /// <returns>The resources, with such fields required; the same instances where nothing changes.</returns>
    public static IReadOnlyList<RestResource> ApplyFormDefaults(TypeRegistry registry, IReadOnlyList<RestResource> rest, IEnumerable<HubContract> hubs)
    {
        if (registry.FormFieldDefaults.Count == 0)
            return rest;

        var json = JsonPayloads(registry.SnapshotOrdered(), rest, hubs);
        bool Strict(RestFormField field)
            => registry.FormFieldDefaults.TryGetValue(field, out var dto) && (json.Fields(dto) & TypeDirections.Sent) != 0;

        return rest
            .Select(resource => resource.Operations.Any(o => o.Form?.Fields.Any(Strict) == true)
                ? resource with
                {
                    Operations = resource.Operations
                        .Select(o => o.Form is { } form && form.Fields.Any(Strict)
                            ? o with { Form = form with { Fields = form.Fields.Select(f => Strict(f) ? f with { IsRequired = true } : f).ToList() } }
                            : o)
                        .ToList(),
                }
                : resource)
            .ToList();
    }

    /// <summary>
    /// A member of a query object is read by model binding, also where the serializer would not
    /// read the property: a collection or an object without a setter is filled in place.
    /// </summary>
    /// <returns>The types, and the members some query object or form object sends, as (record, field).</returns>
    private static (List<TypeDefinition> Types, IReadOnlySet<(string Record, string Field)> Read) MarkQueryMembers(
        IReadOnlyList<TypeDefinition> types, IEnumerable<RestResource> rest)
    {
        var records = types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        var read = new HashSet<(string Record, string Field)>();

        void Collect(TypeRef owner, IReadOnlyList<RestQueryMember>? members)
        {
            if (members is null || owner is not NamedTypeRef named)
                return;

            foreach (var member in members)
            {
                // The field is the record's own or one of a base's.
                for (TypeId? id = named.Target; id is { } current && records.TryGetValue(current.Value, out var record); id = record.BaseType)
                {
                    if (record.Fields.Any(f => f.Name == member.Field))
                    {
                        read.Add((record.Id.Value, member.Field));
                        break;
                    }
                }

                Collect(member.Type, member.Members);
            }
        }

        foreach (var parameter in rest.SelectMany(r => r.Operations).SelectMany(o => o.Parameters))
            Collect(parameter.Type, parameter.QueryMembers);
        // An object in a form is bound member by member, as a query object is (#294).
        foreach (var field in rest.SelectMany(r => r.Operations).SelectMany(o => o.Form?.Fields ?? []))
            Collect(field.Type, field.Members);

        var marked = types
            .Select(type => type is RecordType record && record.Fields.Any(f => !f.IsReadByServer && read.Contains((record.Id.Value, f.Name)))
                ? record with
                {
                    Fields = record.Fields
                        .Select(f => read.Contains((record.Id.Value, f.Name)) ? f with { IsReadByServer = true } : f)
                        .ToList(),
                }
                : type)
            .ToList();
        return (marked, read);
    }

    private static IEnumerable<TypeRef> QueryMemberTypes(IReadOnlyList<RestQueryMember>? members)
        => members?.SelectMany(m => QueryMemberTypes(m.Members).Prepend(m.Type)) ?? [];

    private sealed class Pass(Dictionary<string, TypeDefinition> byId)
    {
        // What positions and the fields of other types name the type in.
        private readonly Dictionary<string, TypeDirections> _used = new(StringComparer.Ordinal);

        // What a record's fields cross the wire in: _used, and for a base what its derived records add.
        private readonly Dictionary<string, TypeDirections> _fields = new(StringComparer.Ordinal);
        private readonly Queue<(string Id, TypeDirections Direction)> _pending = new();

        /// <summary>The directions the type is used in.</summary>
        public TypeDirections Of(TypeId id) => _used.GetValueOrDefault(id.Value);

        /// <summary>The directions the type's fields cross the wire in; none when nothing needs the type.</summary>
        public TypeDirections Fields(TypeId id) => _fields.GetValueOrDefault(id.Value);

        public void Seed(IEnumerable<TypeRef> references, TypeDirections direction)
        {
            foreach (var id in references.SelectMany(TypeReferences.NamedTargets))
                Mark(id.Value, direction, asBase: false);
        }

        /// <param name="id">The id a reference names: a record's, an enum's or an alias's.</param>
        /// <param name="direction">One direction.</param>
        /// <param name="asBase">
        /// True for the base of a record: the base's fields are the record's, but nothing names
        /// the base, and the record is not every variant of a polymorphic base. A reference to
        /// such a base means the union as well.
        /// </param>
        public void Mark(string id, TypeDirections direction, bool asBase)
        {
            Add(id, direction, asBase);
            if (!asBase)
                Add(id + TypeGraphWalker.UnionIdSuffix, direction, asBase: false);
        }

        private void Add(string id, TypeDirections direction, bool asBase)
        {
            if (!byId.ContainsKey(id))
                return;

            if (!asBase)
                _used[id] = _used.GetValueOrDefault(id) | direction;

            var known = _fields.GetValueOrDefault(id);
            if ((known & direction) == direction)
                return;

            _fields[id] = known | direction;
            _pending.Enqueue((id, direction));
        }

        public void Run()
        {
            while (_pending.Count > 0)
            {
                var (id, direction) = _pending.Dequeue();
                switch (byId[id])
                {
                    case RecordType record:
                        if (record.BaseType is { } baseId)
                            Mark(baseId.Value, direction, asBase: true);
                        var fields = record.Fields.Where(f => direction == TypeDirections.Sent ? f.IsReadByServer : f.IsWrittenByServer);
                        Seed(fields.Select(f => f.Type), direction);
                        if (record.AdditionalProperties is { } extra)
                            Seed([extra.ValueType], direction);
                        break;
                    case UnionType union:
                        foreach (var variant in union.Variants)
                            Mark(variant.Target.Value, direction, asBase: false);
                        break;
                    case AliasType alias:
                        Seed([alias.Target], direction);
                        break;
                }
            }
        }
    }
}
