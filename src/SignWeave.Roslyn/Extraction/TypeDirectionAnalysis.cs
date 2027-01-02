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
/// record is used in: no shape has it. Only one a base has as well stays: it says that the
/// record does not have the base's (#485).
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
                ? record with { Directions = pass.Of(type.Id), Fields = record.Fields.Where(f => Crosses(f, crossed) || IsOfABase(record, f.Name, byId)).Select(f => AsText(f, crossed, byId)).ToList() }
                : type with { Directions = pass.Of(type.Id) });
        }

        if (removed.Count > 0)
            diagnostics.RemoveAll(removed.Contains);
    }

    /// <summary>
    /// A field the client sends as a text (#315) has that text type (a <c>string</c>, a list of
    /// them, a dictionary of them) where its record is never received: no shape has the record's
    /// type then, which is not emitted for it.
    /// </summary>
    private static FieldShape AsText(FieldShape field, TypeDirections directions, IReadOnlyDictionary<string, TypeDefinition> types)
        => field.IsSentAsText && (directions & TypeDirections.Received) == 0
            ? field with { Type = TypeShapes.TextOf(field.Type, id => types.TryGetValue(id.Value, out var t) && FlatValues.IsObject(t)) }
            : field;

    /// <summary>
    /// Whether a base of the record has a field of that name. The record's own hides it in every
    /// shape (<see cref="TypeShapes.Merge"/>): without it, a member the class overrides with
    /// <c>[BindNever]</c> or hides with a getter-only one would come back through the base.
    /// </summary>
    private static bool IsOfABase(RecordType record, string field, IReadOnlyDictionary<string, TypeDefinition> types)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { record.Id.Value };
        for (var id = record.BaseType; id is { } current && seen.Add(current.Value) && types.GetValueOrDefault(current.Value) is RecordType below; id = below.BaseType)
        {
            if (below.Fields.Any(f => f.Name == field))
                return true;
        }
        return false;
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
            && registry.KeyDemanded.Count == 0 && registry.TextFields.Count == 0)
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
            // A text model binding reads, which the client sends as a string (#315). It is
            // required exactly where the server refuses a request without it. An optional one is
            // new to the type, unless it was sent as an object before.
            if (registry.TextFields.Contains(key) && onlyBound)
            {
                var demanded = registry.TextDemanded.Contains(key);
                field = field with { IsSentAsText = true, IsReadByServer = true, IsRequired = demanded, IsExplicitlyRequired = demanded };
                if (!demanded && !registry.TextInPlace.Contains(key))
                    field = field with { IsAddedForText = true };
            }
            return field;
        }

        var applied = types
            .Select(type => type is RecordType record ? record with { Fields = record.Fields.Select(f => Apply(record, f)).ToList() } : type)
            .ToList();
        return registry.TextFields.Count == 0 ? applied : MarkObjectsOfText(applied, json);
    }

    /// <summary>
    /// Marks an optional object field as new to its type (<see cref="FieldShape.IsAddedForText"/>)
    /// where everything its object sends is new (#315): before, nothing of it was sent, so its
    /// type did not have the field. This holds two and more levels down as well.
    /// </summary>
    private static IReadOnlyList<TypeDefinition> MarkObjectsOfText(IReadOnlyList<TypeDefinition> types, Pass json)
    {
        var records = types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        bool OnlyNew(TypeId id)
            => records.TryGetValue(id.Value, out var record)
               && record.Fields.Where(f => f.IsReadByServer).ToList() is { Count: > 0 } sent
               && sent.All(f => f.IsAddedForText);

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var record in records.Values.ToList())
            {
                if ((json.Fields(record.Id) & TypeDirections.Sent) != 0)
                    continue;
                var fields = record.Fields
                    .Select(f => !f.IsAddedForText && !f.IsRequired && f.IsReadByServer && f.Type is NamedTypeRef named && OnlyNew(named.Target)
                        ? f with { IsAddedForText = true }
                        : f)
                    .ToList();
                if (!fields.SequenceEqual(record.Fields))
                {
                    records[record.Id.Value] = record with { Fields = fields };
                    changed = true;
                }
            }
        }

        return types.Select(t => t is RecordType r ? records[r.Id.Value] : t).ToList();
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
    /// Decides what the client's type has for a member that model binding reads from one text
    /// the backend's own code parses (#315, <see cref="TypeRegistry.SentAsText"/>). The member of
    /// the query object or the form object is a <c>string</c> the client sends under its key.
    /// <list type="bullet">
    ///   <item>Where the record is never a JSON payload a client sends, the request shape has the
    ///   field as an optional <c>string</c> (<see cref="FieldShape.IsSentAsText"/>).</item>
    ///   <item>Where the record is a JSON payload as well, the field keeps the record's type: a
    ///   JSON body reads it as an object. The TypeScript family gives the query or form parameter
    ///   a type of its own with the <c>string</c> in it.</item>
    ///   <item>The .NET client has one record per type. Where a JSON payload or a response has the
    ///   field as an object, that record cannot hold the text, so the member is left out of the
    ///   request, with <c>SW2007</c> or <c>SW2005</c>, as before.</item>
    /// </list>
    /// </summary>
    /// <returns>The resources, without the members the .NET client cannot send; the same instances where nothing changes.</returns>
    public static IReadOnlyList<RestResource> ApplyTextMembers(
        TypeRegistry registry, IReadOnlyList<RestResource> rest, IEnumerable<HubContract> hubs, IEnumerable<TypeId> globalArmTypes,
        bool dotNet, List<SignWeaveDiagnostic> diagnostics)
    {
        if (registry.SentAsText.Count == 0)
            return rest;

        hubs = hubs.ToList();
        var types = registry.SnapshotOrdered();
        var json = JsonPayloads(types, rest, hubs);
        var received = ReceivedPayloads(types, rest, hubs, globalArmTypes);

        // Where the client cannot hold the text: the reason, by (record, field).
        var leftOut = new Dictionary<(string Record, string Field), string>();
        foreach (var key in registry.SentAsText)
        {
            var id = new TypeId(key.Record);
            var inJson = (json.Fields(id) & TypeDirections.Sent) != 0;
            if (dotNet && (inJson || (received.Fields(id) & TypeDirections.Received) != 0))
                leftOut[key] = inJson ? "a JSON payload" : "a response";
            else if (!inJson)
                registry.TextFields.Add(key);
        }

        var records = types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        (string Record, string Field)? Declared(TypeRef owner, string field)
        {
            for (TypeId? id = (owner as NamedTypeRef)?.Target; id is { } current && records.TryGetValue(current.Value, out var record); id = record.BaseType)
            {
                if (record.Fields.Any(f => f.Name == field))
                    return (record.Id.Value, field);
            }
            return null;
        }

        IReadOnlyList<RestQueryMember>? Without(IReadOnlyList<RestQueryMember>? members, TypeRef owner, string path, Action<string, string> report)
        {
            if (members is null)
                return null;
            var kept = new List<RestQueryMember>();
            foreach (var member in members)
            {
                var memberPath = path + "." + member.Field;
                if (member.Members is null && Declared(owner, member.Field) is { } key && leftOut.TryGetValue(key, out var where))
                {
                    // Left out as before #315; a record that is only bound does not ask for it (#294).
                    registry.NeverBound.Add(key);
                    report(memberPath, where);
                    continue;
                }

                if (member.Members is null)
                {
                    kept.Add(member);
                    continue;
                }

                // An object of which nothing is left is not sent either, as before #315.
                var nested = Without(member.Members, member.Type, memberPath, report)!;
                if (nested.Count == 0)
                {
                    if (Declared(owner, member.Field) is { } objectKey)
                        registry.NeverBound.Add(objectKey);
                    continue;
                }
                kept.Add(ReferenceEquals(nested, member.Members) ? member : member with { Members = nested });
            }
            return kept.Count == members.Count && kept.SequenceEqual(members) ? members : kept;
        }

        // Whether everything an object sends is a text that #315 added, so that earlier versions
        // did not send the object at all.
        bool OnlyNewText(IReadOnlyList<RestQueryMember> members, TypeRef owner)
            => members.Count > 0 && members.All(m => m.Members is { } nested
                ? OnlyNewText(nested, m.Type)
                : Declared(owner, m.Field) is { } key && registry.SentAsText.Contains(key) && !registry.TextInPlace.Contains(key)
                  && !registry.BindingRequired.Contains(key) && !registry.BoundNotNull.Contains(key));

        // A form field that earlier versions did not have goes after the others, so that the form
        // record's parameters keep their places (#315). A demanded one stays where it is.
        IReadOnlyList<RestFormField> Ordered(IReadOnlyList<RestFormField> fields)
        {
            var added = fields.Where(f => !f.IsRequired && f.Members is { } members && OnlyNewText(members, f.Type)).ToList();
            return added.Count == 0 ? fields : [.. fields.Except(added), .. added];
        }

        string Message(string path, string where, string what)
            => $"'{path}' is or holds a type the backend parses from one text, which model binding reads. The dotnet client has one record for its type, "
               + $"which {where} has as an object, so it cannot hold that text, and the member is left out of the {what}. "
               + "The typescript, vue and react clients send that text.";

        return rest.Select(resource => resource with
        {
            Operations = resource.Operations.Select(operation =>
            {
                var label = registry.OperationLabels.GetValueOrDefault(operation.Responses) ?? $"{resource.Name}.{operation.Name}";
                void Report(DiagnosticDescriptor descriptor, string path, string where, string what)
                    => diagnostics.Add(new SignWeaveDiagnostic(descriptor, label, Message(path, where, what)));

                return operation with
                {
                    Parameters = operation.Parameters
                        .Select(p => p.QueryMembers is null ? p : p with
                        {
                            QueryMembers = Without(p.QueryMembers, p.Type, p.Name, (path, where) => Report(
                                p.MembersInForm ? DiagnosticCatalog.FormFieldOmitted : DiagnosticCatalog.QueryMemberOmitted, path, where, p.MembersInForm ? "form" : "request")),
                        })
                        .ToList(),
                    Form = operation.Form is { } form
                        ? form with
                        {
                            Fields = Ordered(form.Fields
                                .Select(f => f.Members is null ? f : f with
                                {
                                    Members = Without(f.Members, f.Type, f.Name, (path, where) => Report(DiagnosticCatalog.FormFieldOmitted, path, where, "form")),
                                })
                                .Where(f => f.Members is not { Count: 0 })
                                .ToList()),
                        }
                        : null,
                };
            }).ToList(),
        }).ToList();
    }

    /// <summary>The records a response, a hub result or a hub event's parameter names, and what they reference.</summary>
    private static Pass ReceivedPayloads(
        IReadOnlyList<TypeDefinition> types, IEnumerable<RestResource> rest, IEnumerable<HubContract> hubs, IEnumerable<TypeId> globalArmTypes)
    {
        var received = new Pass(types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal));
        received.Seed(rest.SelectMany(r => r.Operations).SelectMany(o => o.Responses).SelectMany(r => r.BodyTypes), TypeDirections.Received);
        if (rest.Any(r => r.Operations.Count > 0))
            received.Seed(globalArmTypes.Select(id => (TypeRef)new NamedTypeRef { Target = id }), TypeDirections.Received);
        received.Seed(hubs.SelectMany(h => h.ServerMethods).Select(m => m.ReturnType).OfType<TypeRef>(), TypeDirections.Received);
        received.Seed(hubs.SelectMany(h => h.ReceiverMethods).SelectMany(m => m.Parameters).Select(p => p.Type), TypeDirections.Received);
        received.Run();
        return received;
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
                        // A field sent as a text (#315) sends no value of its type.
                        var fields = record.Fields.Where(f => direction == TypeDirections.Sent ? f.IsReadByServer && !f.IsSentAsText : f.IsWrittenByServer);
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
