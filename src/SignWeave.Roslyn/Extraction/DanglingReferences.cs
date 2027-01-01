using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The last extraction pass (#45, ADR 0021): every reference to a type that has no definition in
/// the model — a type outside the include set, or a framework/package type (ADR 0014) — is
/// reported as SW4002 and replaced with the any-type (TypeScript <c>unknown</c>, .NET <c>object</c>),
/// so no emitter ever renders a name that isn't defined.
/// </summary>
internal static class DanglingReferences
{
    private static readonly PrimitiveRef Any = new(PrimitiveKind.Object);

    /// <param name="model">The extracted model.</param>
    /// <param name="whyMissing">Explains why a referenced type has no definition.</param>
    /// <param name="diagnostics">Receives one SW4002 per referencing member and missing type.</param>
    public static Model Repair(Model model, Func<TypeId, string> whyMissing, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var defined = model.Types.Select(t => t.Id.Value).ToHashSet(StringComparer.Ordinal);
        var pass = new Pass(defined, whyMissing, diagnostics);

        return model with
        {
            Types = model.Types.Select(pass.Type).ToList(),
            Rest = model.Rest.Select(resource => resource with
            {
                Operations = resource.Operations.Select(op => pass.Operation(resource, op)).ToList(),
            }).ToList(),
            Hubs = model.Hubs.Select(hub => hub with
            {
                ServerMethods = hub.ServerMethods.Select(m => pass.HubMethod(hub, m)).ToList(),
                ReceiverMethods = hub.ReceiverMethods.Select(m => pass.HubMethod(hub, m)).ToList(),
            }).ToList(),
        };
    }

    private sealed class Pass(HashSet<string> defined, Func<TypeId, string> whyMissing, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        private readonly HashSet<(string Subject, string Target)> _reported = [];

        public TypeDefinition Type(TypeDefinition type) => type switch
        {
            RecordType record => record with
            {
                Fields = record.Fields.Select(f => f with { Type = Map(f.Type, $"{record.Id.Value}.{f.Name}") }).ToList(),
                AdditionalProperties = record.AdditionalProperties is { } extra
                    ? extra with { ValueType = Map(extra.ValueType, $"{record.Id.Value}.{extra.MemberName}") }
                    : null,
            },
            AliasType alias => alias with { Target = Map(alias.Target, alias.Id.Value) },
            _ => type,
        };

        public RestOperation Operation(RestResource resource, RestOperation op)
        {
            var subject = $"{resource.Name}.{op.Name}";
            return op with
            {
                // A header parameter is in no generated signature, so a type it alone uses has no
                // definition (#176). Its reference falls back like any other; there is nothing to report.
                Parameters = op.Parameters.Select(p => p with
                {
                    Type = Map(p.Type, subject, report: TypeReferences.IsEmitted(p)),
                    QueryMembers = Members(p.QueryMembers),
                }).ToList(),
                Body = op.Body is { } body ? body with { Type = Map(body.Type, subject) } : null,
                // A form field names its type in the method's signature, as a parameter does (#302).
                Form = op.Form is { } form
                    ? form with { Fields = form.Fields.Select(f => f with { Type = Map(f.Type, subject), Members = Members(f.Members) }).ToList() }
                    : null,
                Responses = op.Responses.Select(r => r with { BodyTypes = r.BodyTypes.Select(b => Map(b, subject)).ToList(), Forms = r.Forms?.Select(f => f with { Type = Map(f.Type, subject) }).ToList() }).ToList(),
            };
        }

        /// <summary>
        /// The members of a query object with their types repaired (#302). A member's type is the
        /// type of its record's field, which reports the missing type already; the member only
        /// has to name no type the client lacks, for the builders of the adapters.
        /// </summary>
        private IReadOnlyList<RestQueryMember>? Members(IReadOnlyList<RestQueryMember>? members)
            => members?.Select(m => m with { Type = Map(m.Type, "", report: false), Members = Members(m.Members) }).ToList();

        public HubMethod HubMethod(HubContract hub, HubMethod method)
        {
            var subject = $"{hub.Name}.{method.Name}";
            return method with
            {
                Parameters = method.Parameters.Select(p => p with { Type = Map(p.Type, subject) }).ToList(),
                ReturnType = method.ReturnType is { } returnType ? Map(returnType, subject) : null,
            };
        }

        private TypeRef Map(TypeRef type, string subject, bool report = true) => type switch
        {
            NamedTypeRef named when !defined.Contains(named.Target.Value) => report ? Report(named.Target, subject) : Any,
            NamedTypeRef named => named with { TypeArguments = named.TypeArguments.Select(a => Map(a, subject, report)).ToList() },
            ListTypeRef list => list with { Element = Map(list.Element, subject, report) },
            ArrayTypeRef array => array with { Element = Map(array.Element, subject, report) },
            MapTypeRef map => map with { Key = Map(map.Key, subject, report), Value = Map(map.Value, subject, report) },
            _ => type,
        };

        private PrimitiveRef Report(TypeId target, string subject)
        {
            if (_reported.Add((subject, target.Value)))
            {
                // A collection that holds itself can have a record for another reason, as a variant of a union (#467).
                var name = TypeRegistry.NameOf(target);
                var what = defined.Contains(name) ? "which is not typed here" : "which is not generated";
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.DanglingTypeReference,
                    subject,
                    $"references '{name}', {what} ({whyMissing(target)}); "
                    + "the reference falls back to 'unknown' (TypeScript) / 'object' (.NET)."));
            }
            return Any;
        }
    }
}
