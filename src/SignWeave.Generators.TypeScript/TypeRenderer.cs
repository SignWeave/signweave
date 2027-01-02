using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Renders an IR <see cref="TypeRef"/> to a TypeScript type expression.
/// Top-level nullability is the caller's job — this only handles the type's
/// own shape and element nullability inside collections.
/// </summary>
internal static class TypeRenderer
{
    /// <summary>
    /// Renders <paramref name="typeRef"/> to a TypeScript type expression. A
    /// <see cref="NamedTypeRef"/> is emitted under the name <paramref name="typeNames"/>
    /// resolves for its target, so a type-level <c>[ClientRename]</c> is honoured.
    /// When <paramref name="ownedTypes"/> is provided, any <see cref="NamedTypeRef"/>
    /// whose <c>Target</c> is not present in the set is an external/unmapped type
    /// and falls back to <c>unknown</c> (prevents dangling references in generated TS).
    /// Pass <c>null</c> (the default) to suppress the ownership check — backward-compatible
    /// with callers that don't have model context.
    /// <paramref name="direction"/> is the direction of the position the type stands in: a type
    /// with two shapes is named by its request shape where it is sent (ADR 0033), and so is
    /// every type inside it: an element, a value, a type argument.
    /// <paramref name="numbers"/> is how the server writes the numbers in it (ADR 0042), for a
    /// position the client receives; a position it sends keeps <c>number</c>, which the server
    /// always reads.
    /// </summary>
    public static string Render(
        TypeRef typeRef, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes = null, TypeDirections direction = TypeDirections.Received,
        NumberWireFormat numbers = NumberWireFormat.Number) => typeRef switch
        {
            PrimitiveRef prim => RenderPrimitive(prim.Kind, numbers),
            NamedTypeRef named => RenderNamed(named, typeNames, ownedTypes, direction, numbers),
            TypeParameterRef tp => TsSyntax.TypeParameter(tp.Name),
            ArrayTypeRef arr => RenderElement(arr.Element, arr.ElementNullable, typeNames, ownedTypes, direction, numbers, inArray: true) + "[]",
            ListTypeRef list => RenderElement(list.Element, list.ElementNullable, typeNames, ownedTypes, direction, numbers, inArray: true) + "[]",
            MapTypeRef map => $"{{ [key: string]: {RenderElement(map.Value, map.ValueNullable, typeNames, ownedTypes, direction, numbers, inArray: false)} }}",
            BinaryRef => "Blob",
            _ => "unknown",
        };

    /// <summary>
    /// A number as the server writes it (ADR 0042): <c>number</c>; a string with the number,
    /// <c>`${number}`</c>, where it writes numbers as strings; and for a <c>float</c> or
    /// <c>double</c> the names of <c>NaN</c> and the infinities where it writes them as strings.
    /// </summary>
    private static string RenderNumber(PrimitiveKind kind, NumberWireFormat numbers)
    {
        var number = (numbers & NumberWireFormat.String) != 0 ? "`${number}`" : "number";
        var named = NumberKinds.IsFloating(kind) && numbers != NumberWireFormat.Number;
        return named ? number + " | \"NaN\" | \"Infinity\" | \"-Infinity\"" : number;
    }

    private static string RenderPrimitive(PrimitiveKind kind, NumberWireFormat numbers) => kind switch
    {
        _ when numbers != NumberWireFormat.Number && NumberKinds.IsNumber(kind) => RenderNumber(kind, numbers),
        PrimitiveKind.Boolean => "boolean",
        PrimitiveKind.String => "string",
        PrimitiveKind.Byte or PrimitiveKind.SByte
            or PrimitiveKind.Int16 or PrimitiveKind.UInt16
            or PrimitiveKind.Int32 or PrimitiveKind.UInt32
            or PrimitiveKind.Int64 or PrimitiveKind.UInt64
            or PrimitiveKind.Single or PrimitiveKind.Double or PrimitiveKind.Decimal => "number",
        PrimitiveKind.Guid => "string",
        PrimitiveKind.Uri => "string",
        PrimitiveKind.DateTime or PrimitiveKind.DateTimeOffset
            or PrimitiveKind.DateOnly or PrimitiveKind.TimeOnly
            or PrimitiveKind.TimeSpan => "string",
        PrimitiveKind.Bytes => "string",
        PrimitiveKind.Object => "unknown",
        _ => "unknown",
    };

    private static string RenderNamed(NamedTypeRef named, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes, TypeDirections direction, NumberWireFormat numbers)
    {
        // An external type without a mapping: not a known BCL primitive and not an owned emitted type.
        if (ownedTypes is not null && !ownedTypes.Contains(named.Target))
            return "unknown";

        var baseName = typeNames.Resolve(named.Target, direction);
        if (named.TypeArguments.Count == 0)
            return baseName;

        var args = string.Join(", ", named.TypeArguments.Select((a, i) => Render(a, typeNames, ownedTypes, direction, numbers) + (named.NullableArguments.Contains(i) ? " | null" : "")));
        return $"{baseName}<{args}>";
    }

    private static string RenderElement(
        TypeRef element, bool nullable, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes, TypeDirections direction, NumberWireFormat numbers, bool inArray)
    {
        var rendered = Render(element, typeNames, ownedTypes, direction, numbers);
        if (!nullable)
            // A number that may be a name is a union: `(number | "NaN")[]`.
            return inArray && element is PrimitiveRef && rendered.Contains(" | ", StringComparison.Ordinal) ? $"({rendered})" : rendered;

        // For union-y inner types, parens keep precedence sensible:
        //   `(string | null)[]`, `{ [key: string]: string | null }` (no parens needed inside braces).
        return $"({rendered} | null)";
    }
}
