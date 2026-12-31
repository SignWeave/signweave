using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The params objects of the client methods (#413, ADR 0044): a method takes its plain query
/// values and its header values as one parameter, an object with a member per value, whose type
/// <c>&lt;Controller&gt;&lt;Action&gt;Params</c> is exported from <c>rest-client.ts</c>.
/// </summary>
/// <remarks>
/// A caller names each value, so a value the backend inserts, moves or makes optional cannot take
/// the place of another one, and one it removes or renames is a compile error. There is no other
/// style and no threshold: a single value is in an object too.
/// </remarks>
internal sealed class ParamsObjects
{
    private readonly Dictionary<RestOperation, string> _names = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Names the types of the model's operations. Two that come out the same get a trailing
    /// <c>_</c>, the later in the model's order, as the Variables types of <c>queries.ts</c> do.
    /// </summary>
    public ParamsObjects(Model model)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var resource in model.Rest)
        {
            foreach (var op in resource.Operations.Where(op => op.Parameters.Any(IsMember)))
            {
                var method = RestClientEmitter.ClientMethodName(resource, op);
                var name = resource.Name + char.ToUpperInvariant(method[0]) + method[1..] + "Params";
                while (!taken.Add(name))
                    name += "_";
                _names[op] = name;
                names.Add(name);
            }
        }
        Names = names;
    }

    /// <summary>The names of all the types, in the model's order.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The name of the operation's type. Only for an operation with a value that is a member.</summary>
    public string NameOf(RestOperation op) => _names[op];

    /// <summary>
    /// Whether the parameter is a member of the params object: a plain query value, a dictionary
    /// included, or a header value. A route value and an object that is sent member by member
    /// (<see cref="RestParameter.QueryMembers"/>, ADR 0031) are parameters of their own.
    /// </summary>
    public static bool IsMember(RestParameter p)
        => p.Location == RestParameterLocation.Header || (p.Location == RestParameterLocation.Query && p.QueryMembers is null);

    /// <summary>
    /// The declaration of an operation's type, one member per value in the order of the action's
    /// parameters, under the name the parameter has there, a reserved word as it is. A member that
    /// may be left out takes an explicit undefined too, as a parameter does, also under
    /// <c>exactOptionalPropertyTypes</c>.
    /// </summary>
    public void AppendDeclaration(StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames)
    {
        var values = op.Parameters.Where(IsMember).ToList();
        if (values.Count == 0)
            return;

        var kinds = values.All(p => p.Location == RestParameterLocation.Query) ? "query values"
            : values.All(p => p.Location == RestParameterLocation.Header) ? "header values"
            : "query and header values";
        sb.Append("/** The ").Append(kinds).Append(" client.rest.").Append(ClientEntry.MemberName(resource.Name)).Append('.').Append(RestClientEmitter.ClientMethodName(resource, op))
          .AppendLine(" takes. */");
        sb.Append("export interface ").Append(NameOf(op)).AppendLine(" {");
        foreach (var p in values)
        {
            DocComments.Append(sb, p.XmlDoc, obsolete: null, indent: "    ");
            sb.Append("    ").Append(Member(p.Name, RestClientEmitter.ParameterType(p, typeNames), !p.IsRequired)).AppendLine(";");
        }
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>A member of a Params or a Variables type: one that may be left out takes undefined as well.</summary>
    public static string Member(string name, string type, bool isOptional)
        => TsSyntax.Key(name) + (isOptional ? "?: " : ": ") + type + (isOptional ? " | undefined" : "");
}
