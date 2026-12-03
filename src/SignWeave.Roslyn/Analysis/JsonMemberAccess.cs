using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Whether System.Text.Json reads a property from a payload and whether it writes it into one
/// (ADR 0033), with the serializer's default settings. A property it does neither with never
/// crosses the wire.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><b>Written:</b> the property has a public getter, or a getter and
///   <c>[JsonInclude]</c>.</item>
///   <item><b>Read:</b> it has a public setter (<c>init</c> counts), or a setter and
///   <c>[JsonInclude]</c>; or the constructor the serializer creates the object through has a
///   parameter of its name; or it is a collection or an object without a setter on which the
///   property or its type asks for <c>JsonObjectCreationHandling.Populate</c>.</item>
///   <item><b>[JsonIgnore]:</b> without a condition, or with <c>Always</c>, neither;
///   <c>WhenReading</c> not read; <c>WhenWriting</c> not written. The other conditions are about
///   single values and leave both alone.</item>
/// </list>
/// Whether a member is read is a fact about the member <b>and the type that is deserialized</b>:
/// the constructor is the one of that type, so a getter-only member a base declares is read for
/// a derived type whose constructor binds it, and not for the base alone, or the reverse.
/// The premise is <c>JsonMemberPremiseTests</c>, which asks the real serializer.
/// </remarks>
internal static class JsonMemberAccess
{
    private const string JsonIgnoreAttribute = "System.Text.Json.Serialization.JsonIgnoreAttribute";
    private const string JsonIncludeAttribute = "System.Text.Json.Serialization.JsonIncludeAttribute";
    private const string JsonConstructorAttribute = "System.Text.Json.Serialization.JsonConstructorAttribute";
    private const string CreationHandlingAttribute = "System.Text.Json.Serialization.JsonObjectCreationHandlingAttribute";

    // The values of System.Text.Json.Serialization.JsonIgnoreCondition.
    private const int IgnoreNever = 0;
    private const int IgnoreAlways = 1;
    private const int IgnoreWhenWritingDefault = 2;
    private const int IgnoreWhenWritingNull = 3;
    private const int IgnoreWhenWriting = 4;
    private const int IgnoreWhenReading = 5;

    // The value of System.Text.Json.Serialization.JsonObjectCreationHandling.Populate.
    private const int Populate = 1;

    /// <param name="property">The property, declared by <paramref name="type"/> or by one of its bases.</param>
    /// <param name="type">The type the serializer reads or writes.</param>
    /// <param name="options">What the options say about members; the default is the serializer's.</param>
    public static (bool IsRead, bool IsWritten) Of(IPropertySymbol property, INamedTypeSymbol type, JsonMemberOptions options = default)
    {
        var condition = IgnoreCondition(property);
        if (condition == IgnoreAlways)
            return (false, false);

        var included = Has(property, JsonIncludeAttribute);
        var hasSetter = property.SetMethod is { } setter && (included || setter.DeclaredAccessibility == Accessibility.Public);

        // IgnoreReadOnlyProperties: a property without a setter the serializer may use is not
        // written, unless it is a collection (measured, ADR 0042). Reading is unchanged.
        var isWritten = condition != IgnoreWhenWriting
            && property.GetMethod is { } getter
            && (included || getter.DeclaredAccessibility == Accessibility.Public)
            && !(options.IgnoreReadOnlyProperties && !hasSetter && !IsCollection(property.Type));

        var isRead = condition != IgnoreWhenReading
            && (property.SetMethod is not null
                ? hasSetter
                : IsConstructorParameter(property, type) || IsPopulated(property, type));

        return (isRead, isWritten);
    }

    /// <summary>An array, or a type that implements <c>IEnumerable</c> other than <c>string</c>: what the serializer writes as a JSON array or object of entries.</summary>
    private static bool IsCollection(ITypeSymbol type)
        => type is IArrayTypeSymbol
           || (type.SpecialType != SpecialType.System_String
               && (type.SpecialType == SpecialType.System_Collections_IEnumerable
                   || type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable)));

    /// <summary>
    /// Whether the serializer writes a field and reads it (ADR 0042). It writes one that has
    /// <c>[JsonInclude]</c>, of any accessibility, and a public one where the options have
    /// <c>IncludeFields</c>; a static field never. It reads such a field unless it is
    /// <c>readonly</c>; a <c>readonly</c> one only through a parameter of the constructor.
    /// It does not write a <c>readonly</c> one where the options have <c>IgnoreReadOnlyFields</c>,
    /// <c>[JsonInclude]</c> or not (measured). <c>[JsonIgnore]</c> applies as to a property.
    /// </summary>
    /// <param name="field">The field, declared by <paramref name="type"/> or by one of its bases.</param>
    /// <param name="type">The type the serializer reads or writes.</param>
    /// <param name="options">What the options say about members.</param>
    public static (bool IsRead, bool IsWritten) Of(IFieldSymbol field, INamedTypeSymbol type, JsonMemberOptions options)
    {
        if (field.IsStatic || field.IsConst || field.IsImplicitlyDeclared
            || !(Has(field, JsonIncludeAttribute) || (options.IncludeFields && field.DeclaredAccessibility == Accessibility.Public)))
        {
            return (false, false);
        }

        var condition = IgnoreCondition(field);
        if (condition == IgnoreAlways)
            return (false, false);

        var isRead = condition != IgnoreWhenReading
            && (!field.IsReadOnly || DeserializationConstructor(type)?.Parameters.Any(p => string.Equals(p.Name, field.Name, StringComparison.OrdinalIgnoreCase)) == true);
        var isWritten = condition != IgnoreWhenWriting && !(options.IgnoreReadOnlyFields && field.IsReadOnly);
        return (isRead, isWritten);
    }

    /// <summary>
    /// Whether the serializer may leave the property's key out of what it writes (ADR 0033): the
    /// condition on the property, else the one of the options, applies to a value the property
    /// can have. Any other condition on the property, <c>Never</c> included, switches the
    /// options' condition off.
    /// <list type="bullet">
    ///   <item><c>WhenWritingNull</c> leaves out a <c>null</c>, so it needs a member that can
    ///   be null: a nullable one; a reference without nullable annotations (nullable reference
    ///   types switched off), of which nothing says that it is never null; a member whose type
    ///   is a type parameter, unless that is constrained to a value type.</item>
    ///   <item><c>WhenWritingDefault</c> also leaves out the default of a value type, and so
    ///   that of any type parameter.</item>
    /// </list>
    /// </summary>
    /// <param name="property">A property the serializer writes.</param>
    /// <param name="isNullable">Whether its value may be <c>null</c> by its type.</param>
    /// <param name="defaultCondition">The condition of the serializer's options.</param>
    public static bool MayBeOmitted(IPropertySymbol property, bool isNullable, Core.IR.IgnoreCondition defaultCondition)
        => MayBeOmitted(property, property.Type, isNullable, defaultCondition);

    /// <summary>The same for a field (ADR 0042).</summary>
    public static bool MayBeOmitted(IFieldSymbol field, bool isNullable, Core.IR.IgnoreCondition defaultCondition)
        => MayBeOmitted(field, field.Type, isNullable, defaultCondition);

    private static bool MayBeOmitted(ISymbol property, ITypeSymbol type, bool isNullable, Core.IR.IgnoreCondition defaultCondition)
    {
        var condition = IgnoreCondition(property) switch
        {
            null => defaultCondition,
            IgnoreWhenWritingNull => Core.IR.IgnoreCondition.WhenWritingNull,
            IgnoreWhenWritingDefault => Core.IR.IgnoreCondition.WhenWritingDefault,
            IgnoreNever or _ => Core.IR.IgnoreCondition.Never,
        };

        var canBeNull = isNullable
            || (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.None)
            || type is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false };

        return condition switch
        {
            Core.IR.IgnoreCondition.WhenWritingNull => canBeNull,
            Core.IR.IgnoreCondition.WhenWritingDefault => canBeNull || type.IsValueType || type is ITypeParameterSymbol,
            _ => false,
        };
    }

    /// <summary>
    /// The value of <c>[JsonIgnore(Condition = …)]</c> on the property, <c>Always</c> for the
    /// attribute without one, or null without the attribute.
    /// </summary>
    public static int? IgnoreCondition(ISymbol property)
    {
        var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == JsonIgnoreAttribute);
        if (attribute is null)
            return null;
        return attribute.NamedArguments.FirstOrDefault(n => n.Key == "Condition").Value.Value is int condition ? condition : IgnoreAlways;
    }

    /// <summary>
    /// The serializer passes a value to the constructor it uses for every parameter whose name
    /// is a property's, without regard to case. It uses the constructor with
    /// <c>[JsonConstructor]</c>, else a public one without parameters, else the only public one.
    /// </summary>
    private static bool IsConstructorParameter(IPropertySymbol property, INamedTypeSymbol type)
        => DeserializationConstructor(type)?.Parameters.Any(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase)) == true;

    private static IMethodSymbol? DeserializationConstructor(INamedTypeSymbol type)
    {
        if (type.InstanceConstructors.FirstOrDefault(c => Has(c, JsonConstructorAttribute)) is { } marked)
            return marked;

        var accessible = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToList();
        if (type.TypeKind == TypeKind.Struct || accessible.Any(c => c.Parameters.Length == 0))
            return null;
        return accessible is [var only] ? only : null;
    }

    /// <summary>
    /// With <c>Populate</c> the serializer fills the collection or the object a property without
    /// a setter already holds. A value and an array cannot be filled.
    /// </summary>
    private static bool IsPopulated(IPropertySymbol property, INamedTypeSymbol type)
    {
        if (property.GetMethod is null
            || !property.Type.IsReferenceType
            || property.Type.SpecialType == SpecialType.System_String
            || property.Type is IArrayTypeSymbol)
        {
            return false;
        }

        return CreationHandling(property) is { } own ? own == Populate : CreationHandling(type) == Populate;
    }

    private static int? CreationHandling(ISymbol symbol)
        => symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == CreationHandlingAttribute)
            ?.ConstructorArguments.FirstOrDefault().Value as int?;

    private static bool Has(ISymbol symbol, string attribute)
        => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute);
}

/// <summary>
/// The settings of the JSON options that decide which members the serializer writes and reads
/// (ADR 0042). The default is the serializer's: no public fields, read-only members written.
/// </summary>
/// <param name="IncludeFields"><c>IncludeFields</c>: every public field is written and read.</param>
/// <param name="IgnoreReadOnlyFields"><c>IgnoreReadOnlyFields</c>: a <c>readonly</c> field is not written.</param>
/// <param name="IgnoreReadOnlyProperties"><c>IgnoreReadOnlyProperties</c>: a property without a setter is not written, unless it is a collection.</param>
internal readonly record struct JsonMemberOptions(bool IncludeFields, bool IgnoreReadOnlyFields, bool IgnoreReadOnlyProperties)
{
    public static JsonMemberOptions Of(Core.IR.JsonContext context)
        => new(context.IncludeFields, context.IgnoreReadOnlyFields, context.IgnoreReadOnlyProperties);
}
