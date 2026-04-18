using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Renders an IR <see cref="TypeRef"/> to a TypeScript type expression.
/// Top-level nullability is the caller's job — this only handles the type's
/// own shape and element nullability inside collections.
/// </summary>
internal static class TypeRenderer
{
    public static string Render(TypeRef typeRef) => typeRef switch
    {
        PrimitiveRef prim => RenderPrimitive(prim.Kind),
        NamedTypeRef named => RenderNamed(named),
        TypeParameterRef tp => tp.Name,
        ArrayTypeRef arr => RenderElement(arr.Element, arr.ElementNullable) + "[]",
        ListTypeRef list => RenderElement(list.Element, list.ElementNullable) + "[]",
        MapTypeRef map => $"{{ [key: string]: {RenderElement(map.Value, map.ValueNullable)} }}",
        _ => "unknown",
    };

    private static string RenderPrimitive(PrimitiveKind kind) => kind switch
    {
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

    private static string RenderNamed(NamedTypeRef named)
    {
        var baseName = Naming.TypeIdToTsName(named.Target);
        if (named.TypeArguments.Count == 0)
            return baseName;

        var args = string.Join(", ", named.TypeArguments.Select(Render));
        return $"{baseName}<{args}>";
    }

    private static string RenderElement(TypeRef element, bool nullable)
    {
        var rendered = Render(element);
        if (!nullable)
            return rendered;

        // For union-y inner types, parens keep precedence sensible:
        //   `(string | null)[]`, `{ [key: string]: string | null }` (no parens needed inside braces).
        return $"({rendered} | null)";
    }
}
