using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.WireNaming;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Says which serializers write and read each type (#62, ADR 0036) and sets
/// <see cref="TypeDefinition.Surfaces"/>: the controllers' (<c>AddJsonOptions</c>), the hubs'
/// (<c>AddJsonProtocol</c>), or both. The hubs' options are those of the JSON hub protocol and
/// independent of the controllers' (<c>SignalRJsonPremiseTests</c>).
/// <list type="bullet">
///   <item>A type only hubs use is built again with the hubs' context, so that its facts are
///   theirs: the format of an enum, a field the server may leave out. An adapter names its
///   fields with that context's policy (<see cref="SerializationContext.Of"/>).</item>
///   <item>A type both use keeps the controllers' form, which is right for REST.</item>
///   <item>Where the hubs write such a type differently, a hub member whose signature reaches it
///   would be typed wrongly, and is left out with SW3022 (<see cref="LeaveOutDiffering"/>). The
///   TypeScript family describes every difference in its types. The .NET client gives each hub
///   connection the hubs' options and the REST client the controllers', so there an enum's
///   format counts, which its generated attributes fix for both, and whether a member is on the
///   wire at all (<c>IncludeFields</c>, <c>IgnoreReadOnly…</c>, ADR 0042): a record has one set
///   of members, and a member only one side writes or reads is lost on the other.</item>
/// </list>
/// </summary>
/// <remarks>
/// Runs in two steps on the extracted operations and hub methods: before the unreferenced types go,
/// the hub members that reach a type the two write differently are left out; after, the surfaces
/// of what is left are set.
/// </remarks>
internal sealed class JsonSurfaceAnalysis
{
    private readonly TypeRegistry _registry;
    private readonly SerializationContext _serialization;
    private readonly TypeRegistry? _hubTypes;

    private JsonSurfaceAnalysis(TypeRegistry registry, SerializationContext serialization, TypeRegistry? hubTypes)
    {
        _registry = registry;
        _serialization = serialization;
        _hubTypes = hubTypes;
    }

    /// <summary>Builds the types again with the hubs' context, where it would build them otherwise.</summary>
    public static JsonSurfaceAnalysis Prepare(
        TypeRegistry registry,
        FilterContext filter,
        SerializationContext serialization,
        IReadOnlyDictionary<string, NamingConvention> restEnumConverters,
        IReadOnlyDictionary<string, NamingConvention> signalREnumConverters,
        IEnumerable<HubContract> hubs,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        var byId = registry.SnapshotOrdered().ToDictionary(t => t.Id.Value, StringComparer.Ordinal);
        var hubReached = Reach(TypeReferences.Of([], hubs), byId);

        // The facts of a type depend on the enum formats and the ignore condition; where the hubs'
        // options agree with the controllers' on these, a type is built alike for both.
        var hubTypes = hubReached.Count == 0 || SameFacts(serialization.Rest, serialization.SignalR, restEnumConverters, signalREnumConverters)
            ? null
            : BuildForHubs(hubReached, registry, filter, serialization.SignalR, signalREnumConverters, compilation, ownedAssemblies);
        return new JsonSurfaceAnalysis(registry, serialization, hubTypes);
    }

    /// <summary>
    /// Leaves out each hub method and receiver event whose signature reaches a type that REST uses
    /// too and that the hubs write differently, with SW3022. "Reaches" is what the type graph
    /// connects: a parameter's, a result's or an argument's type, the types of its fields, its
    /// bases, the variants of a polymorphic base, type arguments and elements. Nothing is left out
    /// where one of the two contexts is a guess (SW1001 says so): a difference is no fact then.
    /// </summary>
    /// <param name="rest">The operations.</param>
    /// <param name="globalArmTypes">The bodies of the global arms, which are REST's too.</param>
    /// <param name="hubs">The hubs, each with its class's full name.</param>
    /// <param name="bothKnown">Whether both contexts are known rather than guessed.</param>
    /// <param name="mirrorsWire">The target's types are the JSON itself (the TypeScript family); else only an enum's names and the members on the wire count.</param>
    /// <param name="warnings">Receives SW3022.</param>
    public IReadOnlyList<(string SourceName, HubContract Hub)> LeaveOutDiffering(
        IEnumerable<RestResource> rest,
        IEnumerable<TypeId> globalArmTypes,
        IReadOnlyList<(string SourceName, HubContract Hub)> hubs,
        bool bothKnown,
        bool mirrorsWire,
        ICollection<SignWeaveDiagnostic> warnings)
    {
        if (!bothKnown || hubs.Count == 0)
            return hubs;

        rest = rest.ToList();
        var byId = _registry.SnapshotOrdered().ToDictionary(t => t.Id.Value, StringComparer.Ordinal);
        var hasOperations = rest.Any(r => r.Operations.Count > 0);
        var restReached = Reach(TypeReferences.Of(rest, []).Concat(hasOperations ? globalArmTypes : []), byId);

        var differing = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in restReached)
        {
            var inRest = byId[id];
            var inHubs = _hubTypes?.DefinitionFor(inRest.Id) ?? inRest;
            if (Difference(inRest, _serialization.Rest, inHubs, _serialization.SignalR, mirrorsWire) is { } difference)
                differing[id] = difference;
        }

        if (differing.Count == 0)
            return hubs;

        return hubs.Select(h =>
        {
            var hubClass = h.SourceName[(h.SourceName.LastIndexOf('.') + 1)..];
            bool Keeps(HubMethod method, IEnumerable<TypeRef> types)
            {
                var reached = Reach(types.SelectMany(TypeReferences.NamedTargets), byId);
                var differ = reached.Where(differing.ContainsKey).Order(StringComparer.Ordinal).ToList();
                if (differ.Count == 0)
                    return true;

                var name = method.InvocationName ?? method.Name;
                var enumFix = differ.Any(t => byId[t] is EnumType { WireFormat: StringEnumWireFormat })
                    ? "AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))"
                    : null;
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.HubPayloadWrittenOtherwise,
                    $"{hubClass}.{name}",
                    $"'{hubClass}.{name}' reaches {string.Join(" and ", differ.Select(t => $"'{t}' ({differing[t]})"))}, which REST uses too, and the hubs' JSON options "
                    + "write otherwise than the controllers'. The client has one form of a type, the controllers', so the hub member would be typed wrongly on the wire, and it is left out. "
                    + (enumFix is not null
                        ? $"Configure the hub protocol like MVC, {enumFix}, and it is generated."
                        : "Configure AddJsonProtocol like AddJsonOptions (from one helper for both), and it is generated.")
                    + " serialization.signalR.* in signweave.yaml only says what the hubs' options are where SignWeave reads them wrongly."));
                return false;
            }

            var hub = h.Hub;
            var serverMethods = hub.ServerMethods.Where(m => Keeps(m, m.Parameters.Select(p => p.Type).Concat(m.ReturnType is { } r ? [r] : []))).ToList();
            var receiverMethods = hub.ReceiverMethods.Where(m => Keeps(m, m.Parameters.Select(p => p.Type).Concat(m.ReturnType is { } r ? [r] : []))).ToList();
            return serverMethods.Count == hub.ServerMethods.Count && receiverMethods.Count == hub.ReceiverMethods.Count
                ? h
                : (h.SourceName, hub with { ServerMethods = serverMethods, ReceiverMethods = receiverMethods });
        }).ToList();
    }

    /// <summary>Sets the surfaces of the types that are left, and gives a type only hubs use the hubs' facts.</summary>
    public void Apply(
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs,
        IEnumerable<TypeId> globalArmTypes,
        List<SignWeaveDiagnostic> warnings)
    {
        rest = rest.ToList();
        var types = _registry.SnapshotOrdered();
        var byId = types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);

        var hasOperations = rest.Any(r => r.Operations.Count > 0);
        var restReached = Reach(TypeReferences.Of(rest, []).Concat(hasOperations ? globalArmTypes : []), byId);
        var hubReached = Reach(TypeReferences.Of([], hubs), byId);

        foreach (var type in types)
        {
            var surfaces = (restReached.Contains(type.Id.Value) ? JsonSurfaces.Rest : JsonSurfaces.None)
                | (hubReached.Contains(type.Id.Value) ? JsonSurfaces.Hubs : JsonSurfaces.None);
            var forHubs = _hubTypes?.DefinitionFor(type.Id) ?? type;

            if (surfaces == JsonSurfaces.Hubs && !ReferenceEquals(forHubs, type))
            {
                _registry.Register(forHubs with { Surfaces = surfaces });
                // What was reported about the type is what the hubs' context gives.
                var before = _registry.ReplaceDiagnostics(type.Id, _hubTypes!.DiagnosticsFor(type.Id));
                warnings.RemoveAll(before.Contains);
                warnings.AddRange(_hubTypes.DiagnosticsFor(type.Id));
                continue;
            }

            // A type both use keeps the controllers' form; where the hubs write it otherwise, no
            // hub member that reaches it is left (LeaveOutDiffering), or one context is a guess.
            _registry.Register(type with { Surfaces = surfaces });
        }
    }

    /// <summary>What the references reach, through fields, bases, variants and type arguments.</summary>
    private static HashSet<string> Reach(IEnumerable<TypeId> roots, IReadOnlyDictionary<string, TypeDefinition> byId)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(roots.Select(id => id.Value));
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            if (!byId.TryGetValue(id, out var type) || !reached.Add(id))
                continue;

            foreach (var referenced in TypeReferences.Of(type))
                pending.Enqueue(referenced.Value);
            pending.Enqueue(id + TypeGraphWalker.UnionIdSuffix);
        }

        return reached;
    }

    private static bool SameFacts(
        JsonContext rest, JsonContext signalR, IReadOnlyDictionary<string, NamingConvention> restEnums, IReadOnlyDictionary<string, NamingConvention> signalREnums)
        => rest.StringEnumsEnabled == signalR.StringEnumsEnabled
           && (!rest.StringEnumsEnabled || rest.DefaultEnumNaming == signalR.DefaultEnumNaming)
           && rest.DefaultIgnoreCondition == signalR.DefaultIgnoreCondition
           && rest.IncludeFields == signalR.IncludeFields
           && rest.IgnoreReadOnlyFields == signalR.IgnoreReadOnlyFields
           && rest.IgnoreReadOnlyProperties == signalR.IgnoreReadOnlyProperties
           && rest.NumberFormat == signalR.NumberFormat
           && restEnums.Count == signalREnums.Count
           && restEnums.All(e => signalREnums.TryGetValue(e.Key, out var naming) && naming == e.Value);

    /// <summary>The types the hubs use, built again with the hubs' context, with what that reports about them.</summary>
    private static TypeRegistry BuildForHubs(
        HashSet<string> hubReached,
        TypeRegistry registry,
        FilterContext filter,
        JsonContext signalR,
        IReadOnlyDictionary<string, NamingConvention> signalREnumConverters,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        var seeds = hubReached
            .Select(id => registry.SymbolFor(new TypeId(id)))
            .OfType<INamedTypeSymbol>()
            .ToList();
        var types = new TypeRegistry();
        // The walker builds with the context it is given as REST's.
        TypeGraphWalker.Walk(
            seeds, types, new SerializationContext { Rest = signalR, SignalR = signalR }, compilation, filter, ownedAssemblies, [], signalREnumConverters);
        return types;
    }

    /// <summary>
    /// How the two contexts write a type differently, in words; null where they write it alike.
    /// <paramref name="mirrorsWire"/>: the wire names of the fields and whether a field may be left
    /// out count, as they do for a type that mirrors the JSON. Otherwise only an enum's names and
    /// whether a member is on the wire and written do.
    /// </summary>
    private static string? Difference(TypeDefinition inRest, JsonContext rest, TypeDefinition inHubs, JsonContext signalR, bool mirrorsWire)
    {
        switch (inRest, inHubs)
        {
            case (EnumType restEnum, EnumType hubEnum):
                var (restForm, hubForm) = (EnumForm(restEnum), EnumForm(hubEnum));
                return restForm == hubForm ? null : $"the enum is written as {restForm} for REST and as {hubForm} for hubs";

            case (RecordType restRecord, RecordType hubRecord):
                var differences = new List<string>();
                foreach (var field in restRecord.Fields)
                {
                    var hubField = hubRecord.Fields.FirstOrDefault(f => f.Name == field.Name);
                    var (restName, hubName) = (WireName(field, rest), hubField is null ? null : WireName(hubField, signalR));
                    // A public field is on the wire only where IncludeFields says so, and a
                    // read-only member is written only where IgnoreReadOnly… does not leave it out
                    // (ADR 0042). Every client loses such a member on one side, the .NET one too.
                    if (hubField is null)
                    {
                        differences.Add($"'{restName}' is on the wire for REST and not for hubs");
                        continue;
                    }
                    if (field.IsWrittenByServer != hubField.IsWrittenByServer)
                    {
                        differences.Add(field.IsWrittenByServer ? $"'{restName}' is written for REST and not for hubs" : $"'{restName}' is written for hubs and not for REST");
                        continue;
                    }
                    if (!mirrorsWire)
                        continue;
                    if (restName != hubName)
                        differences.Add($"'{restName}' for REST and '{hubName}' for hubs");
                    else if (field.MayBeOmittedByServer != hubField.MayBeOmittedByServer)
                        differences.Add($"'{restName}' is {Omission(field)} for REST and {Omission(hubField)} for hubs");
                    else if (field.NumberFormat != hubField.NumberFormat)
                        differences.Add($"'{restName}' has {Numbers(field)} for REST and {Numbers(hubField)} for hubs");
                }

                differences.AddRange(hubRecord.Fields
                    .Where(f => restRecord.Fields.All(r => r.Name != f.Name))
                    .Select(f => $"'{WireName(f, signalR)}' is on the wire for hubs and not for REST"));
                return differences.Count == 0 ? null : string.Join("; ", differences);

            default:
                return null;
        }

        static string Omission(FieldShape field) => field.MayBeOmittedByServer ? "left out by an ignore condition" : "always written";

        // How the numbers of a field are written (ADR 0042).
        static string Numbers(FieldShape field) => field.NumberFormat switch
        {
            NumberWireFormat.Number => "numbers",
            NumberWireFormat.NamedFloatingPointLiterals => "numbers and \"NaN\" or \"Infinity\" as strings",
            _ => "numbers as strings",
        };
    }

    private static string EnumForm(EnumType type) => type.WireFormat is StringEnumWireFormat
        ? "names (" + string.Join(", ", type.Members.Select(m => m.WireName)) + ")"
        : "numbers";

    private static string WireName(FieldShape field, JsonContext context) => field.WireName ?? JsonNaming.Apply(field.Name, context.PropertyNaming);
}
