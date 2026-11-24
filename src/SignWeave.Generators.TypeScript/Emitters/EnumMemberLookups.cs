using System.Globalization;
using System.Text;
using System.Text.Json;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The lookups from an enum value as TypeScript holds it to the C# member name (#163, ADR 0029).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>TypeScript holds a string enum by its wire name and an integer enum by its number.
///   Model binding reads a path, query or form value by the member name: it knows neither the
///   naming policy nor <c>[JsonStringEnumMemberName]</c>.</item>
///   <item>A lookup is a module-level <c>Map</c> in <c>rest-client.ts</c>. Only the enums a
///   client writes get one, and only where a value differs from its member name.</item>
///   <item>A value without an entry is written as it is: a member whose wire name is its name,
///   and a number without a member, such as a combination of flags, which binding reads too.</item>
/// </list>
/// </remarks>
internal sealed class EnumMemberLookups
{
    private readonly Dictionary<TypeId, EnumType> _enums;
    private readonly TypeNameResolver _typeNames;
    private readonly SortedDictionary<string, string> _declarations = new(StringComparer.Ordinal);

    public EnumMemberLookups(Model model, TypeNameResolver typeNames)
    {
        _enums = model.Types.OfType<EnumType>().ToDictionary(e => e.Id);
        _typeNames = typeNames;
    }

    /// <summary>Whether <paramref name="name"/> could be the name of a lookup; a parameter of that name would hide it.</summary>
    public static bool IsLookupName(string name)
        => name.StartsWith("__", StringComparison.Ordinal) && name.EndsWith("MemberNames", StringComparison.Ordinal);

    /// <summary>
    /// The text of <paramref name="value"/> as model binding reads it: the member name for an
    /// enum that has a lookup, else <c>String(value)</c>.
    /// </summary>
    public string Text(TypeRef type, string value)
        => For(type) is { } lookup ? $"{lookup}.get({value}) ?? String({value})" : $"String({value})";

    /// <summary>
    /// <paramref name="value"/> for a runtime helper that takes any value and writes it with
    /// <c>String()</c>: the member name for an enum that has a lookup, else the value itself.
    /// </summary>
    public string Raw(TypeRef type, string value)
        => For(type) is { } lookup ? $"{lookup}.get({value}) ?? {value}" : value;

    /// <summary>Emits the lookups that were asked for, in the order of their names.</summary>
    public void AppendDeclarations(StringBuilder sb)
    {
        foreach (var declaration in _declarations.Values)
            sb.AppendLine(declaration).AppendLine();
    }

    /// <summary>The name of the lookup for <paramref name="type"/>, or null when it is no enum or needs none.</summary>
    private string? For(TypeRef type)
    {
        if (type is not NamedTypeRef named || !_enums.TryGetValue(named.Target, out var enumType))
            return null;

        var entries = Entries(enumType);
        if (entries.Count == 0)
            return null;

        var typeName = _typeNames.Resolve(enumType.Id);
        var name = "__" + typeName + "MemberNames";
        _declarations[name] =
            $"/** The C# member names of {typeName}, which model binding reads in a path, a query and a form (ADR 0029). */\n"
            + $"const {name}: ReadonlyMap<unknown, string> = new Map<unknown, string>([{string.Join(", ", entries)}]);";
        return name;
    }

    private static List<string> Entries(EnumType enumType)
    {
        var entries = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Add(string key, string memberName)
        {
            if (keys.Add(key))
                entries.Add($"[{key}, {JsonSerializer.Serialize(memberName)}]");
        }

        foreach (var member in enumType.Members)
        {
            if (enumType.WireFormat is IntegerEnumWireFormat)
                Add(member.IntegerValue.ToString(CultureInfo.InvariantCulture), member.Name);
            else if (member.WireName != member.Name)
                Add(JsonSerializer.Serialize(member.WireName), member.Name);
        }

        // A property-level string converter writes the explicit name whatever the enum's own format (ADR 0023).
        foreach (var member in enumType.Members)
        {
            if (member.ExplicitWireName is { } explicitName && explicitName != member.Name)
                Add(JsonSerializer.Serialize(explicitName), member.Name);
        }

        return entries;
    }
}
