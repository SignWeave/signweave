using System.Globalization;
using System.Text;
using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The lookups from an enum value as TypeScript holds it to what a request has to say for it:
/// the C# member name, or the member's number (#163, ADR 0029).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>TypeScript holds a string enum by its wire name. Model binding reads a path, query or
///   form value by the member name: it knows neither the naming policy nor
///   <c>[JsonStringEnumMemberName]</c>. So a wire name is looked up.</item>
///   <item>TypeScript holds an integer enum by its number, which model binding reads in every
///   case, so it is written as it is.</item>
///   <item>Behind a route constraint only a number satisfies (<c>{status:int}</c>) the member
///   name does not match the route. There a wire name is looked up for the member's number.</item>
///   <item>A lookup is a module-level <c>Map</c> in <c>rest-client.ts</c>. Only the enums a
///   client writes get one. A value without an entry is written as it is.</item>
/// </list>
/// </remarks>
internal sealed class EnumMemberLookups
{
    private const string NamesSuffix = "MemberNames";
    private const string NumbersSuffix = "MemberNumbers";

    private readonly Dictionary<TypeId, EnumType> _enums;

    /// <summary>The records and unions of the model, which no query or form value stands for (#290).</summary>
    private readonly HashSet<TypeId> _objects;
    private readonly TypeNameResolver _typeNames;
    private readonly SortedDictionary<string, string> _declarations = new(StringComparer.Ordinal);

    public EnumMemberLookups(Model model, TypeNameResolver typeNames)
    {
        _enums = model.Types.OfType<EnumType>().ToDictionary(e => e.Id);
        _objects = model.Types.Where(FlatValues.IsObject).Select(t => t.Id).ToHashSet();
        _typeNames = typeNames;
    }

    /// <summary>Whether <paramref name="name"/> could be the name of a lookup; a parameter of that name would hide it.</summary>
    public static bool IsLookupName(string name)
        => name.StartsWith("__", StringComparison.Ordinal)
           && (name.EndsWith(NamesSuffix, StringComparison.Ordinal) || name.EndsWith(NumbersSuffix, StringComparison.Ordinal));

    /// <summary>
    /// <see cref="Text"/> for a value a query or a form carries (#290). The type has to be one
    /// value with a known text (<see cref="FlatValues.IsValue"/>): for any other type this
    /// throws, so that no builder writes an object as its <c>String()</c>. The extractor leaves
    /// such a value out with a warning, so the throw is a bug of the generator.
    /// </summary>
    public string ValueText(TypeRef type, string value)
        => FlatValues.IsValue(type, _objects.Contains)
            ? Text(type, value)
            : throw new InvalidOperationException($"A query or a form has no text for a value of {type}; the extractor leaves such a value out.");

    /// <summary>
    /// The text of <paramref name="value"/> as model binding reads it: the member name for an
    /// enum that has a lookup, else <c>String(value)</c>. For an enum with two names that differ
    /// only in case it is the number (#311): model binding reads a name without regard to case
    /// and takes the first member that matches.
    /// </summary>
    public string Text(TypeRef type, string value)
    {
        if (NamesDifferOnlyInCase(type))
        {
            return Numbers(type) is not { } numbers ? $"String({value})"
                : IsFlags(type) ? EachNumber(numbers, value)
                : $"String({numbers}.get({value}) ?? {value})";
        }
        return Names(type) is not { } lookup ? $"String({value})"
            : IsFlags(type) ? EachName(lookup, value)
            : $"{lookup}.get({value}) ?? String({value})";
    }

    private bool NamesDifferOnlyInCase(TypeRef type)
        => type is NamedTypeRef named && _enums.TryGetValue(named.Target, out var enumType) && enumType.HasNamesDifferingOnlyInCase();

    /// <summary>
    /// A combination of a <c>[Flags]</c> enum held as names (#236): each name looked up, the
    /// names joined by ", ", which <c>Enum.Parse</c> reads. A number is written as it is.
    /// </summary>
    private static string EachName(string lookup, string value)
        => $"String({value}).split(\",\").map((n) => {lookup}.get(n.trim()) ?? n.trim()).join(\", \")";

    /// <summary>
    /// A combination of a <c>[Flags]</c> enum held as names, as one number: the numbers of the
    /// names, combined bit by bit (#311). A number is taken as it is.
    /// </summary>
    private static string EachNumber(string lookup, string value)
        => $"String(String({value}).split(\",\").reduce((all, n) => all | Number({lookup}.get(n.trim()) ?? n.trim()), 0))";

    private bool IsFlags(TypeRef type)
        => type is NamedTypeRef named && _enums.TryGetValue(named.Target, out var enumType) && enumType is { IsFlags: true, WireFormat: StringEnumWireFormat };

    /// <summary>
    /// <paramref name="value"/> for a path helper, which takes any value and writes it with
    /// <c>String()</c>: for an enum the form that passes the constraints of
    /// <paramref name="placeholder"/>, looked up where TypeScript holds another one, else the
    /// value itself.
    /// </summary>
    /// <remarks>
    /// Where the constraints do not decide, a string enum is written by its member name and an
    /// integer enum as the number it is.
    /// </remarks>
    public string Raw(TypeRef type, string value, RoutePart placeholder)
    {
        if (type is not NamedTypeRef named || !_enums.TryGetValue(named.Target, out var enumType))
            return value;

        var form = RouteConstraints.EnumForm(placeholder, enumType.Members.Select(m => (m.Name, enumType.NumberOf(m))).ToList());
        var lookup = form switch
        {
            RouteValueForm.Number => Numbers(type),
            // A name could be read as another member's (#311); the number cannot.
            RouteValueForm.Either when enumType.HasNamesDifferingOnlyInCase() => Numbers(type),
            RouteValueForm.Name when enumType.WireFormat is IntegerEnumWireFormat => NamesByNumber(enumType),
            _ => Names(type),
        };
        if (lookup is null)
            return value;
        // A combination of names, which the lookup of names has one entry for each of (#236).
        return form is not RouteValueForm.Number && IsFlags(type)
            ? EachName(lookup, value)
            : $"{lookup}.get({value}) ?? {value}";
    }

    /// <summary>Emits the lookups that were asked for, in the order of their names.</summary>
    public void AppendDeclarations(StringBuilder sb)
    {
        foreach (var declaration in _declarations.Values)
            sb.AppendLine(declaration).AppendLine();
    }

    /// <summary>The lookup of member names for <paramref name="type"/>, or null when it is no enum or needs none.</summary>
    private string? Names(TypeRef type)
    {
        if (type is not NamedTypeRef named || !_enums.TryGetValue(named.Target, out var enumType))
            return null;

        return Declare(
            enumType, NamesSuffix, "string", "names", "which model binding reads in a path, a query and a form",
            Entries(enumType, m => m.WireName != m.Name, m => JsonSerializer.Serialize(m.Name)));
    }

    /// <summary>The lookup of member numbers for <paramref name="type"/>, or null when it is no enum or needs none.</summary>
    private string? Numbers(TypeRef type)
    {
        if (type is not NamedTypeRef named || !_enums.TryGetValue(named.Target, out var enumType))
            return null;

        // Beyond the safe integers JavaScript does not write every digit of a number, or does
        // not have the number at all: such a member's number is here as its digits (#234).
        var exact = enumType.Members.All(m => EnumType.IsSafeInteger(enumType.NumberOf(m)));
        return Declare(
            enumType, NumbersSuffix, exact ? "number" : "number | string", "numbers",
            enumType.HasNamesDifferingOnlyInCase()
                ? "which model binding reads in a path, a query and a form, where it reads two of the names as one"
                : "for a route whose constraint only a number satisfies",
            Entries(enumType, _ => true, m => enumType.NumberOf(m) is var number && EnumType.IsSafeInteger(number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : JsonSerializer.Serialize(number.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// The lookup from the number TypeScript holds for an integer enum to the member name, for a
    /// route whose constraints no number passes (<c>{status:alpha}</c>). Of two members with one
    /// number the first names it, as in <c>Enum.ToString()</c>.
    /// </summary>
    private string? NamesByNumber(EnumType enumType)
    {
        var entries = new List<string>();
        var numbers = new HashSet<Int128>();
        // A member whose number JavaScript does not have has no key here: the number a caller
        // holds for it is a neighbour's (#234, SW4006).
        foreach (var member in enumType.Members.Where(m => EnumType.IsExactDouble(enumType.NumberOf(m)) && numbers.Add(enumType.NumberOf(m))))
            entries.Add($"[{enumType.NumberOf(member).ToString(CultureInfo.InvariantCulture)}, {JsonSerializer.Serialize(member.Name)}]");
        entries.AddRange(Entries(enumType, _ => false, m => JsonSerializer.Serialize(m.Name)));

        return Declare(enumType, "Number" + NamesSuffix, "string", "names", "by number, for a route whose constraints only a name passes", entries);
    }

    private string? Declare(EnumType enumType, string suffix, string valueType, string what, string why, List<string> entries)
    {
        if (entries.Count == 0)
            return null;

        var typeName = _typeNames.Resolve(enumType.Id);
        var name = "__" + typeName + suffix;
        _declarations[name] =
            $"/** The C# member {what} of {typeName}, {why} (ADR 0029). */\n"
            + $"const {name}: ReadonlyMap<unknown, {valueType}> = new Map<unknown, {valueType}>([{string.Join(", ", entries)}]);";
        return name;
    }

    /// <summary>
    /// One entry per value TypeScript can hold for a member and that is not what is sent anyway:
    /// its wire name where the enum is a string (and <paramref name="needsEntry"/> says so), and
    /// its explicit name, which a property-level string converter writes whatever the enum's own
    /// format is (ADR 0023). A number TypeScript holds is sent as it is and has no entry.
    /// </summary>
    private static List<string> Entries(EnumType enumType, Func<EnumMember, bool> needsEntry, Func<EnumMember, string> value)
    {
        var entries = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Add(string key, EnumMember member)
        {
            if (keys.Add(key))
                entries.Add($"[{JsonSerializer.Serialize(key)}, {value(member)}]");
        }

        if (enumType.WireFormat is StringEnumWireFormat)
        {
            foreach (var member in enumType.Members.Where(needsEntry))
                Add(member.WireName, member);
        }

        foreach (var member in enumType.Members)
        {
            if (member.ExplicitWireName is { } explicitName && explicitName != member.Name)
                Add(explicitName, member);
        }

        return entries;
    }
}
