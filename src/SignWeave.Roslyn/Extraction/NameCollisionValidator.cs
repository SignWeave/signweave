using SignWeave.Config;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Fails extraction when two identifiers would clash in the generated output for the current
/// target (issue #54). Emitters reduce every type to its (possibly <c>[ClientRename]</c>d)
/// simple name and every controller/hub to a client name, so two source symbols from different
/// namespaces can land on the same identifier — silently merged interfaces in TypeScript, CS0101
/// in C#. The generator never auto-renames; it reports every clash in one
/// <see cref="ExtractionException"/> and points at <c>[ClientRename]</c>.
/// </summary>
/// <remarks>
/// Runs on the per-target model, i.e. after filters and renames: excluded symbols never take
/// part, and a target-scoped rename resolves a clash only for the targets it names.
/// <para>
/// The TypeScript family emits a type with two shapes twice (ADR 0033): its request shape has
/// the type's name with <see cref="RequestSuffix"/>, which is an emitted identifier like any
/// other and can clash like one. The .NET client has one record per type.
/// </para>
/// </remarks>
internal static class NameCollisionValidator
{
    private const string Hint = "[ClientRename(\"…\")] (optionally scoped with Targets = …).";

    /// <summary>The hint for a type, a controller or a hub, which the target's renames can rename too (#85).</summary>
    private const string TypeHint = "[ClientRename(\"…\")] (optionally scoped with Targets = …), or an entry in the target's renames in signweave.yaml.";

    /// <summary>What the TypeScript family puts behind a type's name for its request shape (ADR 0033).</summary>
    private const string RequestSuffix = "Input";

    /// <summary>Behind a source name, it makes the entry of that type's request shape.</summary>
    private const string RequestShapeMark = "\0";

    private enum TargetFamily
    {
        TypeScript,
        DotNet,

        /// <summary>
        /// A target outside the known adapters (e.g. <see cref="ExtractionOptions.Target"/>'s
        /// <c>"default"</c>). Its model may feed any adapter, so it gets the strictest rules:
        /// the name-only key (which subsumes the .NET name-plus-arity key) and every adapter's
        /// reserved names.
        /// </summary>
        Unknown,
    }

    /// <summary>Where a reserved name clashes with a schema type of the same name.</summary>
    private enum ReservedScope
    {
        /// <summary>Every emitted type — the name is in scope project-wide.</summary>
        Everywhere,

        /// <summary>Types named directly in a REST operation's parameters, body or responses.</summary>
        RestSignatures,

        /// <summary>Types named directly in a hub server method's parameters/return or a receiver's parameters.</summary>
        HubSignatures,

        /// <summary>Types named in REST signatures, once some REST operation has a binary body or a form (ADR 0026).</summary>
        RestSignaturesWithBinaryBodies,
    }

    private sealed record ReservedName(string Name, string Description, ReservedScope Scope);

    /// <summary>
    /// Fixed generator-owned identifiers that share a TypeScript module with imported schema
    /// types. Only the modules that import schema types matter: <c>rest-client.ts</c> and
    /// <c>hub-client.ts</c> import exactly the types named in their signatures (see the TS
    /// emitters' <c>BuildSchemaImport</c>); <c>runtime/http-adapter.ts</c> (<c>HttpRequest</c>,
    /// <c>HttpResponse</c>) and the Vue/React wrappers import no schema types. <c>ApiError</c> is
    /// treated as reserved even when the model happens not to need its import.
    /// </summary>
    private static readonly ReservedName[] TypeScriptReserved =
    [
        new("ApiError", "the generator-owned 'ApiError' imported into rest-client.ts", ReservedScope.RestSignatures),
        new("HttpAdapter", "the generator-owned 'HttpAdapter' imported into rest-client.ts", ReservedScope.RestSignatures),
        new("RequestOptions", "the generator-owned 'RequestOptions' that every REST method takes as its last parameter", ReservedScope.RestSignatures),
        new("HubConnection", "'HubConnection' imported into hub-client.ts from @microsoft/signalr", ReservedScope.HubSignatures),
        new("Unsubscribe", "the generator-owned 'Unsubscribe' declared in hub-client.ts", ReservedScope.HubSignatures),
        new("Blob", "the global 'Blob' that rest-client.ts uses for uploaded files", ReservedScope.RestSignaturesWithBinaryBodies),
        new("FileResponse", "the generator-owned 'FileResponse' that REST clients return for file downloads", ReservedScope.RestSignaturesWithBinaryBodies),
        new("FormData", "the global 'FormData' that rest-client.ts builds for form uploads", ReservedScope.RestSignaturesWithBinaryBodies),
    ];

    /// <summary>
    /// Fixed names that actually clash with a contract in the generated .NET project. Contracts
    /// live in <c>{root}.Contracts</c>, and <c>Rest/RestClients.cs</c> imports nothing besides
    /// that namespace. Two other sources of names do clash:
    /// <list type="bullet">
    ///   <item><c>Internal/GlobalUsings.cs</c> declares project-wide <c>global using DateOnly</c> /
    ///   <c>TimeOnly</c> aliases, and those primitives are rendered unqualified. A contract of that
    ///   name binds first (namespace members and namespace-level usings win over global usings),
    ///   silently retyping every DateOnly/TimeOnly field.</item>
    ///   <item><c>Hubs/HubClients.cs</c> has <c>using Microsoft.AspNetCore.SignalR.Client;</c> next to
    ///   <c>using {root}.Contracts;</c>. A contract sharing a name with a public type of that
    ///   namespace (Microsoft.AspNetCore.SignalR.Client 8.0) is an ambiguous reference (CS0104)
    ///   wherever a hub signature names it.</item>
    /// </list>
    /// </summary>
    private static readonly ReservedName[] DotNetReserved =
    [
        new("DateOnly", "the generator-owned global using alias 'DateOnly' in Internal/GlobalUsings.cs", ReservedScope.Everywhere),
        new("TimeOnly", "the generator-owned global using alias 'TimeOnly' in Internal/GlobalUsings.cs", ReservedScope.Everywhere),
        new("FileResponse", "the generator-owned 'FileResponse' that REST clients return for file downloads", ReservedScope.RestSignaturesWithBinaryBodies),
        new("FileUpload", "the generator-owned 'FileUpload' that REST clients take for form uploads", ReservedScope.RestSignaturesWithBinaryBodies),
        .. new[]
        {
            "HubConnection", "HubConnectionBuilder", "HubConnectionBuilderExtensions",
            "HubConnectionBuilderHttpExtensions", "HubConnectionExtensions", "HubConnectionOptions",
            "HubConnectionState", "IHubConnectionBuilder", "IRetryPolicy", "RetryContext",
        }.Select(name => new ReservedName(
            name,
            $"'Microsoft.AspNetCore.SignalR.Client.{name}', imported alongside the contracts into Hubs/HubClients.cs",
            ReservedScope.HubSignatures)),
    ];

    /// <summary>
    /// Throws an <see cref="ExtractionException"/> listing every collision group (sorted by emitted
    /// name) when any emitted identifier clashes for <paramref name="target"/>.
    /// </summary>
    /// <param name="target">The extraction target (<see cref="ExtractionOptions.Target"/>), named in the message.</param>
    /// <param name="adapter">The target's adapter, which decides the collision rules (ADR 0022).</param>
    /// <param name="types">The emitted type definitions — already filtered and renamed for the target.</param>
    /// <param name="rest">Each included REST resource with its controller's full name.</param>
    /// <param name="hubs">Each included hub with its hub class's full name.</param>
    /// <param name="referencedProjectOf">The referenced project a source name is of, or null for the backend's own (#259).</param>
    public static void Validate(
        string target,
        string adapter,
        IReadOnlyList<TypeDefinition> types,
        IReadOnlyList<(string SourceName, RestResource Resource)> rest,
        IReadOnlyList<(string SourceName, HubContract Hub)> hubs,
        Func<string, string?>? referencedProjectOf = null)
    {
        var family = FamilyOf(adapter);
        var collisions = new List<(string EmittedName, string Message)>();

        collisions.AddRange(TypeCollisions(target, family, types, rest, hubs, referencedProjectOf));
        collisions.AddRange(ClientCollisions(
            target, "Client", "controllers", rest.Select(r => (r.SourceName, r.Resource.Name + "Client")), referencedProjectOf));
        collisions.AddRange(ClientCollisions(
            target, "Hub client", "hubs", hubs.Select(h => (h.SourceName, h.Hub.Name + "HubClient")), referencedProjectOf));
        collisions.AddRange(OperationCollisions(target, family, rest));
        collisions.AddRange(RenameCollisions(target, family, types, rest, hubs));

        if (collisions.Count == 0)
            return;

        var messages = collisions
            .OrderBy(c => c.EmittedName, StringComparer.Ordinal)
            .ThenBy(c => c.Message, StringComparer.Ordinal)
            .Select(c => c.Message)
            .ToList();

        throw new ExtractionException(messages.Count == 1
            ? messages[0]
            : $"Found {messages.Count} output-name collisions:\n" + string.Join("\n", messages.Select(m => "  - " + m)));
    }

    private static IEnumerable<(string EmittedName, string Message)> TypeCollisions(
        string target,
        TargetFamily family,
        IReadOnlyList<TypeDefinition> types,
        IReadOnlyList<(string SourceName, RestResource Resource)> rest,
        IReadOnlyList<(string SourceName, HubContract Hub)> hubs,
        Func<string, string?>? referencedProjectOf)
    {
        // One entry per emitted source type. A polymorphic base record ("Foo") and its union
        // ("Foo:union") are the same source type under the same name — each emitter emits only
        // one of them under that identifier — so they fold into one entry instead of colliding.
        var emitted = new SortedDictionary<string, (string Name, int Arity)>(StringComparer.Ordinal);
        // What the TypeScript family declares for the type besides an interface: an integer enum
        // is a const and a type alias, another enum and a union a type alias (#243).
        var declarations = new Dictionary<string, TypeScriptNames.Declaration>(StringComparer.Ordinal);
        // The request shape of a type with two shapes is a second identifier of the TypeScript
        // family (ADR 0033); a rename of the type renames it with it.
        var shapes = family == TargetFamily.DotNet ? null : new TypeShapes(types);
        foreach (var type in types)
        {
            if (type is PrimitiveType)
                continue;
            // The TypeScript family flattens a base into the records derived from it and emits
            // nothing for a record that is only a base (ADR 0033).
            if (family == TargetFamily.TypeScript && shapes!.IsOnlyABase(type))
                continue;

            var sourceName = StripUnionSuffix(type.Id.Value);
            var arity = type is RecordType record ? record.TypeParameters.Count : 0;
            emitted[sourceName] = emitted.TryGetValue(sourceName, out var existing)
                ? (existing.Name, Math.Max(existing.Arity, arity))
                : (type.Name, arity);
            declarations[sourceName] = declarations.GetValueOrDefault(sourceName) | TypeScriptNames.DeclarationOf(type);

            if (shapes?.HasTwoShapes(type.Id) == true)
                emitted[sourceName + RequestShapeMark] = (type.Name + RequestSuffix, emitted[sourceName].Arity);
        }

        var restSignatures = rest.SelectMany(r => r.Resource.Operations).SelectMany(RestSignatureTypes).ToList();
        var restReferenced = CollectReferencedIds(restSignatures);
        var binaryBodies = restSignatures.Any(t => t is BinaryRef) || rest.Any(r => r.Resource.Operations.Any(op => op.Form is not null));
        var hubReferenced = CollectReferencedIds(hubs.SelectMany(h => HubSignatureTypes(h.Hub)));
        var reserved = ReservedNamesFor(family);

        foreach (var group in emitted.GroupBy(e => CollisionKey(family, e.Value.Name, e.Value.Arity), StringComparer.Ordinal))
        {
            var sources = group.Select(e => e.Key).ToList();
            var (name, arity) = group.First().Value;

            // Reserved names are all non-generic: in .NET a generic contract of that name can
            // coexist with them, in TypeScript it cannot (same key rule as above).
            var clash = (family != TargetFamily.DotNet || arity == 0)
                && reserved.TryGetValue(name, out var reservedName)
                && sources.Any(s => InScope(reservedName.Scope, s, restReferenced, hubReferenced, binaryBodies))
                ? reservedName
                : null;

            var emittedName = DisplayName(family, name, arity);
            if (sources.Count < 2 && clash is null)
            {
                // A name TypeScript gives no type of this kind; only a rename changes it (#243).
                if (family != TargetFamily.DotNet && TypeScriptNames.WhyNotATypeName(name, declarations.GetValueOrDefault(sources[0])) is { } why)
                {
                    yield return (emittedName,
                        $"Type name collision for target '{target}': '{sources[0]}' would be emitted as '{name}', which is {why}. Rename it with " + TypeHint);
                }
                continue;
            }

            yield return (emittedName, TypeCollisionMessage(target, sources, emittedName, clash, referencedProjectOf));
        }
    }

    /// <summary>
    /// The way out of a collision of types, controllers or hubs: a source of a referenced project
    /// can be left out with the target's exclude, by the pattern that names it (#259), before a
    /// rename of one side.
    /// </summary>
    private static string WayOut(IReadOnlyList<string> sources, Func<string, string?>? referencedProjectOf)
    {
        var one = sources.Count == 2 ? "one" : "all but one";
        var referenced = sources
            .Select(s => s.EndsWith(RequestShapeMark, StringComparison.Ordinal) ? s[..^RequestShapeMark.Length] : s)
            .Distinct(StringComparer.Ordinal)
            .Select(s => (Source: s, Project: referencedProjectOf?.Invoke(s)))
            .Where(r => r.Project is not null)
            .ToList();
        if (referenced.Count == 0)
            return $"Rename {one} of them with " + TypeHint;
        var exclude = string.Join(" ", referenced.Select(r =>
            $"'{r.Source}' is of the referenced project '{r.Project}': leave it out with the target's exclude (\"{TargetConfig.TypeNameKey(r.Source)}\"), or"));
        return $"{exclude} rename {one} of them with " + TypeHint;
    }

    private static string TypeCollisionMessage(string target, IReadOnlyList<string> sources, string emittedName, ReservedName? clash, Func<string, string?>? referencedProjectOf)
    {
        var quoted = JoinQuoted(sources);
        var message = $"Type name collision for target '{target}': ";

        if (sources.Count == 1)
        {
            return message + $"{quoted} would be emitted as '{emittedName}', which clashes with {clash!.Description}. "
                + "Rename it with " + TypeHint;
        }

        message += $"{quoted} would {(sources.Count == 2 ? "both" : "all")} be emitted as '{emittedName}'";
        if (clash is not null)
            return message + $", which also clashes with {clash.Description}. Rename them with " + TypeHint;

        return message + ". " + WayOut(sources, referencedProjectOf);
    }

    private static IEnumerable<(string EmittedName, string Message)> ClientCollisions(
        string target,
        string kind,
        string sourceKind,
        IEnumerable<(string SourceName, string ClientName)> clients,
        Func<string, string?>? referencedProjectOf)
    {
        foreach (var group in clients.GroupBy(c => c.ClientName, StringComparer.Ordinal))
        {
            var sources = group.Select(c => c.SourceName).Order(StringComparer.Ordinal).ToList();
            if (sources.Count < 2)
                continue;

            yield return (group.Key,
                $"{kind} name collision for target '{target}': {sourceKind} {JoinQuoted(sources)} would "
                + $"{(sources.Count == 2 ? "both" : "all")} be emitted as '{group.Key}'. "
                + WayOut(sources, referencedProjectOf));
        }
    }

    /// <summary>
    /// Two operations of one resource that would be one method of its client. The families name
    /// a method differently: TypeScript writes the first letter in lower case, and .NET adds the
    /// suffix <c>Async</c> unless the name ends with it (#228), so there <c>Get</c> and
    /// <c>GetAsync</c> are the same method. Overloads never get here, they are named apart
    /// (<see cref="OperationNames"/>, #58); what is left is two actions whose names differ in
    /// nothing a family keeps, and a <c>[ClientRename]</c> to the name of another operation.
    /// </summary>
    private static IEnumerable<(string EmittedName, string Message)> OperationCollisions(
        string target, TargetFamily family, IReadOnlyList<(string SourceName, RestResource Resource)> rest)
    {
        foreach (var (sourceName, resource) in rest)
        {
            // A streaming operation is a member of the TypeScript family only (#272).
            foreach (var group in resource.Operations.Where(op => family != TargetFamily.DotNet || !op.IsStreaming).GroupBy(op => MethodKey(family, op.Name), StringComparer.Ordinal))
            {
                var operations = group
                    .Select(op => $"{op.Method.ToString().ToUpperInvariant()} {(op.Path.StartsWith('/') ? op.Path : (resource.RoutePrefix + "/" + op.Path).Trim('/'))}")
                    .Order(StringComparer.Ordinal)
                    .ToList();
                if (operations.Count < 2)
                    continue;

                var emittedName = MethodName(family, group.First().Name);
                yield return (resource.Name + "." + emittedName,
                    $"Operation name collision for target '{target}': the actions of '{sourceName}' for {JoinQuoted(operations)} would "
                    + $"{(operations.Count == 2 ? "both" : "all")} be emitted as '{emittedName}'. "
                    + $"Give {(operations.Count == 2 ? "one" : "all but one")} of them another name with " + Hint);
            }
        }
    }

    /// <summary>
    /// The clashes a <c>[ClientRename]</c> causes beyond the operations of a resource, which
    /// <see cref="OperationCollisions"/> has (#56): two members of a hub's client, two members
    /// of one record, two members of one form. Two members that have one name without any
    /// rename are not this check's business; it reports what a rename brought about, since the
    /// attribute is what the user can change.
    /// </summary>
    private static IEnumerable<(string EmittedName, string Message)> RenameCollisions(
        string target,
        TargetFamily family,
        IReadOnlyList<TypeDefinition> types,
        IReadOnlyList<(string SourceName, RestResource Resource)> rest,
        IReadOnlyList<(string SourceName, HubContract Hub)> hubs)
    {
        // A hub member's emitted name per family. A method is named like an operation's (the
        // first letter in lower case in TypeScript, one "Async" in .NET, #228); a subscription
        // is "on" or "On" and the event's name.
        var families = family == TargetFamily.Unknown ? [TargetFamily.TypeScript, TargetFamily.DotNet] : new[] { family };
        static string Method(TargetFamily f, string name) => MethodName(f, name);
        static string Event(TargetFamily f, string name) => f == TargetFamily.TypeScript ? "on" + name : "On" + name;
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (source, hub) in hubs)
        {
            foreach (var f in families)
            {
                var members = hub.ServerMethods.Select(m => (Key: Method(f, m.Name), m.Name, Method: m, Kind: "method"))
                    .Concat(hub.ReceiverMethods.Select(m => (Key: Event(f, m.Name), m.Name, Method: m, Kind: "event")));
                foreach (var group in members.GroupBy(m => m.Key, StringComparer.Ordinal).Where(g => g.Count() > 1 && g.Any(m => m.Method.InvocationName is not null)))
                {
                    var sources = group.Select(m => $"{source}.{m.Method.InvocationName ?? m.Name} ({m.Kind})").Order(StringComparer.Ordinal).ToList();
                    var names = group.Select(m => m.Name).Distinct(StringComparer.Ordinal).ToList();
                    var message = MemberMessage(target, "Hub member", "members", sources, names.Count == 1 && group.Select(m => m.Kind).Distinct().Count() == 1 ? names[0] : group.Key, $"the client of '{source}'");
                    if (reported.Add(message))
                        yield return (group.Key, message);
                }
            }
        }

        // Members of a record, the inherited ones included: a derived record has its base's.
        var records = types.OfType<RecordType>().ToDictionary(r => r.Id.Value, StringComparer.Ordinal);
        foreach (var record in records.Values)
        {
            var members = new List<(string Owner, FieldShape Field)>();
            var chain = new List<RecordType>();
            for (var current = record; current is not null && !chain.Contains(current);)
            {
                chain.Insert(0, current);
                current = current.BaseType is { } baseId ? records.GetValueOrDefault(baseId.Value) : null;
            }
            foreach (var owner in chain)
            {
                foreach (var field in owner.Fields)
                {
                    // A field a derived record redeclares is the base's property (ADR 0033).
                    if (!members.Any(m => m.Field.Name == field.Name))
                        members.Add((owner.Id.Value, field));
                }
            }

            foreach (var group in members.GroupBy(m => m.Field.ClientName ?? m.Field.Name, StringComparer.Ordinal))
            {
                var renamed = group.Any(m => m.Field.ClientName is not null);
                // Only where this record is the one that brings the two together.
                if (!renamed || !group.Any(m => m.Owner == record.Id.Value))
                    continue;

                var sources = group.Select(m => $"{m.Owner}.{m.Field.Name}").Order(StringComparer.Ordinal).ToList();
                if (sources.Count > 1)
                {
                    var message = MemberMessage(target, "Member", "properties", sources, group.Key, $"the record '{record.Name}'");
                    if (reported.Add(message))
                        yield return (group.Key, message);
                }
                else if (group.Key == record.Name)
                {
                    yield return (group.Key,
                        $"Member name collision for target '{target}': the property '{sources[0]}' would be emitted as '{group.Key}', the name of its "
                        + "record, which a member cannot have. Change the name its [ClientRename] gives it.");
                }
            }
        }

        // Members of a form's record: one per form key, named after the key or by a rename.
        foreach (var (_, resource) in rest)
        {
            foreach (var op in resource.Operations.Where(op => op.Form is { IsRaw: false }))
            {
                foreach (var group in op.Form!.Fields.GroupBy(field => field.ClientName ?? FormMemberName(field.Name), StringComparer.Ordinal)
                    .Where(g => g.Count() > 1 && g.Any(field => field.ClientName is not null)))
                {
                    var sources = group.Select(field => $"the form key '{field.Name}'").Order(StringComparer.Ordinal).ToList();
                    yield return (group.Key,
                        $"Member name collision for target '{target}': {string.Join(" and ", sources)} of {resource.Name}.{op.Name} would both be the member "
                        + $"'{group.Key}' of the form's record. Change the name a [ClientRename] gives one of them.");
                }
            }
        }
    }

    /// <summary>What two operation names must differ in for the family; an unknown target has every family's rules.</summary>
    private static string MethodKey(TargetFamily family, string name)
    {
        if (family != TargetFamily.TypeScript && name.EndsWith("Async", StringComparison.Ordinal))
            name = name[..^"Async".Length];
        if (family != TargetFamily.DotNet && name.Length > 0)
            name = char.ToLowerInvariant(name[0]) + name[1..];
        return name;
    }

    /// <summary>The method's name as the family writes it; the operation's name for an unknown target.</summary>
    private static string MethodName(TargetFamily family, string name) => family switch
    {
        TargetFamily.TypeScript => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..],
        TargetFamily.DotNet => name.EndsWith("Async", StringComparison.Ordinal) ? name : name + "Async",
        _ => name,
    };

    private static string MemberMessage(string target, string kind, string sourceKind, IReadOnlyList<string> sources, string name, string where)
        => $"{kind} name collision for target '{target}': {sourceKind} {JoinQuoted(sources)} would "
           + $"{(sources.Count == 2 ? "both" : "all")} be emitted as '{name}' in {where}. A [ClientRename] causes this; change the name it gives, "
           + "or scope it with Targets = ….";

    /// <summary>A form key as the .NET client names the member for it: <c>the-file</c> is <c>TheFile</c>.</summary>
    private static string FormMemberName(string key)
    {
        var parts = System.Text.RegularExpressions.Regex.Split(key, "[^A-Za-z0-9]+").Where(p => p.Length > 0);
        var name = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return name.Length == 0 || char.IsDigit(name[0]) ? "_" + name : name;
    }

    private static TargetFamily FamilyOf(string adapter) => adapter switch
    {
        Adapters.TypeScript or Adapters.Vue or Adapters.React => TargetFamily.TypeScript,
        Adapters.DotNet => TargetFamily.DotNet,
        _ => TargetFamily.Unknown,
    };

    /// <summary>
    /// TypeScript has no overloading by arity, so <c>Page</c> and <c>Page&lt;T&gt;</c> are one
    /// identifier; C# declares them side by side, so .NET keys on name plus arity.
    /// </summary>
    private static string CollisionKey(TargetFamily family, string name, int arity)
        => family == TargetFamily.DotNet ? $"{name}`{arity}" : name;

    private static string DisplayName(TargetFamily family, string name, int arity)
        => family == TargetFamily.DotNet && arity > 0 ? $"{name}<{new string(',', arity - 1)}>" : name;

    private static Dictionary<string, ReservedName> ReservedNamesFor(TargetFamily family)
    {
        var names = family switch
        {
            TargetFamily.TypeScript => TypeScriptReserved,
            TargetFamily.DotNet => DotNetReserved,
            _ => [.. TypeScriptReserved, .. DotNetReserved],
        };

        // Unknown targets merge both lists; "HubConnection" and "FileResponse" appear in each — keep the first.
        var byName = new Dictionary<string, ReservedName>(StringComparer.Ordinal);
        foreach (var name in names)
            byName.TryAdd(name.Name, name);
        return byName;
    }

    private static bool InScope(
        ReservedScope scope, string sourceName, HashSet<string> restReferenced, HashSet<string> hubReferenced, bool binaryBodies)
        => scope switch
        {
            ReservedScope.RestSignatures => restReferenced.Contains(sourceName),
            ReservedScope.RestSignaturesWithBinaryBodies => binaryBodies && restReferenced.Contains(sourceName),
            ReservedScope.HubSignatures => hubReferenced.Contains(sourceName),
            _ => true,
        };

    private static IEnumerable<TypeRef> RestSignatureTypes(RestOperation op)
    {
        // What a generated signature names: the path, query and header parameters.
        foreach (var p in op.Parameters.Where(TypeReferences.IsEmitted))
            yield return p.Type;
        if (op.Body is not null)
            yield return op.Body.Type;
        foreach (var field in op.Form?.Fields ?? [])
            yield return field.Type;
        foreach (var body in op.Responses.SelectMany(r => r.BodyTypes))
            yield return body;
    }

    private static IEnumerable<TypeRef> HubSignatureTypes(HubContract hub)
    {
        foreach (var method in hub.ServerMethods)
        {
            foreach (var p in method.Parameters)
                yield return p.Type;
            if (method.ReturnType is not null)
                yield return method.ReturnType;
        }
        foreach (var method in hub.ReceiverMethods)
            foreach (var p in method.Parameters)
                yield return p.Type;
    }

    /// <summary>
    /// The ids of every named type a signature spells out, including generic arguments and
    /// collection elements — the same walk the TS emitters use to build their import lists.
    /// </summary>
    private static HashSet<string> CollectReferencedIds(IEnumerable<TypeRef> typeRefs)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var typeRef in typeRefs)
            Collect(typeRef, ids);
        return ids;

        static void Collect(TypeRef typeRef, HashSet<string> ids)
        {
            switch (typeRef)
            {
                case NamedTypeRef named:
                    ids.Add(StripUnionSuffix(named.Target.Value));
                    foreach (var arg in named.TypeArguments)
                        Collect(arg, ids);
                    break;
                case ArrayTypeRef arr:
                    Collect(arr.Element, ids);
                    break;
                case ListTypeRef list:
                    Collect(list.Element, ids);
                    break;
                case MapTypeRef map:
                    Collect(map.Key, ids);
                    Collect(map.Value, ids);
                    break;
            }
        }
    }

    private static string JoinQuoted(IReadOnlyList<string> names)
    {
        var quoted = names
            .Select(n => n.EndsWith(RequestShapeMark, StringComparison.Ordinal) ? $"'{n[..^RequestShapeMark.Length]}' (its request shape)" : $"'{n}'")
            .ToList();
        return quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[^1];
    }

    private static string StripUnionSuffix(string id)
        => id.EndsWith(":union", StringComparison.Ordinal) ? id[..^":union".Length] : id;
}
