using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// How a value is written into a URL (ADR 0029): one table for a path segment, a query value
/// and an element of a query collection, in the form ASP.NET Core model binding reads back.
/// </summary>
/// <remarks>
/// Each expression has to compile for netstandard2.0 as well, where <c>DateOnly</c> and
/// <c>TimeOnly</c> are aliases of <c>DateTime</c> and <c>TimeSpan</c>.
/// </remarks>
internal static class UrlValue
{
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";

    /// <summary>
    /// A string expression for <paramref name="value"/>, which is not null where the expression
    /// runs. For a nullable value type, pass the underlying value (see <see cref="Unwrap"/>).
    /// </summary>
    public static string Text(string value, TypeRef type, Model model) => type switch
    {
        // Model binding reads a byte[] from one Base64 string, not from a value per byte.
        _ when IsBytes(type) => $"global::System.Convert.ToBase64String({value})",
        PrimitiveRef { Kind: var kind } => kind switch
        {
            PrimitiveKind.String => value,
            // Guid.ToString() is culture-invariant and has no IFormatProvider overload.
            PrimitiveKind.Guid => $"{value}.ToString()",
            // Round-trip format: every tick, and the Z or the offset.
            PrimitiveKind.DateTime or PrimitiveKind.DateTimeOffset => $"{value}.ToString(\"O\", {Invariant})",
            PrimitiveKind.DateOnly => $"{value}.ToString(\"yyyy-MM-dd\", {Invariant})",
            // TimeOnly and TimeSpan share no format string, but both have Ticks. As a TimeSpan a
            // time of day is hh:mm:ss[.fffffff]; a TimeSpan outside a day (netstandard2.0) keeps
            // its text and the server refuses it, where a DateTime would have wrapped it around.
            PrimitiveKind.TimeOnly => $"global::System.TimeSpan.FromTicks({value}.Ticks).ToString(\"c\", {Invariant})",
            PrimitiveKind.TimeSpan => $"{value}.ToString(\"c\", {Invariant})",
            PrimitiveKind.Uri => $"{value}.OriginalString",
            PrimitiveKind.Object => Any(value),
            // bool and the numbers.
            _ => $"{value}.ToString({Invariant})",
        },
        // By number where two member names differ only in case: binding reads a name without
        // regard to case and takes the first match (#311).
        NamedTypeRef named when EnumOf(named, model) is { } enumType && enumType.HasNamesDifferingOnlyInCase() => EnumNumber(value),
        // By name: the generated enum keeps the server's member names, and binding reads them.
        NamedTypeRef named when IsEnum(named, model) => EnumName(value),
        _ => Any(value),
    };

    /// <summary>
    /// <see cref="Text"/> for a value a query or a form carries (#290). The type has to be one
    /// value with a known text (<see cref="FlatValues.IsValue"/>): for any other type this
    /// throws, so that no builder writes an object as its <c>ToString()</c>. The extractor leaves
    /// such a value out with a warning, so the throw is a bug of the generator.
    /// </summary>
    public static string ValueText(string value, TypeRef type, Model model)
    {
        RequireValue(type, model);
        return Text(value, type, model);
    }

    /// <summary>Throws unless the type is one value with a known text, as <see cref="ValueText"/> does.</summary>
    public static void RequireValue(TypeRef type, Model model)
    {
        var objects = Objects.GetValue(model, m => m.Types.Where(FlatValues.IsObject).Select(t => t.Id).ToHashSet());
        if (!FlatValues.IsValue(type, objects.Contains))
            throw new InvalidOperationException($"A query or a form has no text for a value of {type}; the extractor leaves such a value out.");
    }

    /// <summary>The records and unions of each model, which no query or form value stands for; built once per model.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model, HashSet<TypeId>> Objects = new();

    /// <summary>
    /// A string expression for the number of an enum value, for a path segment whose route
    /// constraint only a number satisfies. <paramref name="value"/> is not null.
    /// </summary>
    public static string EnumNumber(string value) => $"{value}.ToString(\"D\")";

    /// <summary>
    /// A string expression for the member name of an enum value, for a path segment whose route
    /// constraints only a name passes. <paramref name="value"/> is not null.
    /// </summary>
    public static string EnumName(string value) => $"{value}.ToString()";

    private static EnumType? EnumOf(NamedTypeRef named, Model model)
        => model.Types.OfType<EnumType>().FirstOrDefault(t => t.Id == named.Target);

    /// <summary>
    /// <see cref="Text"/> for a value that can be null where the expression runs: the empty
    /// string for null.
    /// </summary>
    public static string TextOrEmpty(string value, TypeRef type, Model model)
    {
        var text = Text(Unwrap(value, type, model), type, model);
        if (text == value)
            return $"{value} ?? string.Empty";
        return text == Any(value) ? text : $"{value} is null ? string.Empty : {text}";
    }

    /// <summary>The value of a nullable expression that is known not to be null.</summary>
    public static string Unwrap(string value, TypeRef type, Model model)
        => IsValueType(type, model) ? value + ".Value" : value;

    /// <summary>A <c>byte[]</c>: in a URL it is one Base64 value, not a value per byte.</summary>
    public static bool IsBytes(TypeRef type) => type is PrimitiveRef { Kind: PrimitiveKind.Bytes };

    /// <summary>
    /// Whether the text of a value of this type can be anything, including nothing at all or a
    /// dot segment (ADR 0030). The text of a number, a Guid, a date or an enum member cannot.
    /// </summary>
    public static bool CanBeAnyText(TypeRef type, Model model) => type switch
    {
        // The Base64 text of no bytes is empty.
        _ when IsBytes(type) => true,
        PrimitiveRef { Kind: var kind } => kind is PrimitiveKind.String or PrimitiveKind.Uri or PrimitiveKind.Object,
        NamedTypeRef named => !IsEnum(named, model),
        _ => true,
    };

    /// <summary>The names and numbers of the enum's members, or null when the type is no enum of the model.</summary>
    public static IReadOnlyCollection<(string Name, Int128 Number)>? EnumMembers(NamedTypeRef named, Model model)
        => model.Types.OfType<EnumType>().FirstOrDefault(t => t.Id == named.Target) is { } enumType
            ? enumType.Members.Select(m => (m.Name, enumType.NumberOf(m))).ToList()
            : null;

    public static bool IsEnum(NamedTypeRef named, Model model)
        => model.Types.Any(t => t.Id == named.Target && t is EnumType);

    /// <summary>Whether the type is a C# value type in the generated client, so that its nullable form is <c>Nullable&lt;T&gt;</c>.</summary>
    public static bool IsValueType(TypeRef type, Model model) => type switch
    {
        PrimitiveRef { Kind: var kind } => kind is not (PrimitiveKind.String or PrimitiveKind.Uri or PrimitiveKind.Bytes or PrimitiveKind.Object),
        NamedTypeRef named => IsEnum(named, model),
        _ => false,
    };

    /// <summary>Compiles for every type and for null, which is what makes it the fallback.</summary>
    private static string Any(string value) => $"(global::System.Convert.ToString({value}, {Invariant}) ?? string.Empty)";
}
