using System.Globalization;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// The default a parameter of a generated record can have, for a member a request may leave out
/// (#223, addendum to ADR 0033).
/// </summary>
/// <remarks>
/// A caller who leaves a member out must get what a request without the key gets: the server's
/// own default, whatever it is. The record is serialized as a whole, so two things can stand for
/// "left out":
/// <list type="bullet">
///   <item><b>A nullable member</b> defaults to <c>null</c>, and a <c>null</c> there is not
///   written: the key is left out of a JSON body (<c>WhenWritingNull</c> on the property), and
///   out of a query, as every null is. The server applies its default, constant or computed.</item>
///   <item><b>A value that is not nullable</b> cannot be absent, so it is sent. Its default is
///   the constant of the source (<c>int Page = 1</c>), which is what the server assumes without
///   the key. Without a constant in the source it has no default.</item>
///   <item><b>A reference that is not nullable</b> (<c>string Title = ""</c>, a list) has no
///   default: an empty text in a query is refused by the server, and a list has no constant.</item>
/// </list>
/// Which parameters actually get their default is decided by <see cref="RecordMembers.Defaults"/>:
/// only those at the end of the record, since no parameter is moved.
/// <para>
/// System.Text.Json fills a key that is missing in what the client <em>reads</em> with the
/// parameter's default as well. So a constant other than the type's own default is not carried
/// for a member the server may leave out of a response (ADR 0033, section 5) in a record the
/// client also reads: a <c>0</c> the server left out would arrive as that constant.
/// </para>
/// </remarks>
internal static class RecordDefaults
{
    /// <param name="Expression">The parameter's default.</param>
    /// <param name="IsLeftOutWhenNull">Whether the property's key is left out of the JSON when the value is null.</param>
    public sealed record Default(string Expression, bool IsLeftOutWhenNull);

    /// <summary>
    /// The default the parameter for <paramref name="field"/> can have in a record that is used
    /// in <paramref name="directions"/>, or null when it can have none.
    /// </summary>
    public static Default? Of(FieldShape field, TypeDirections directions, Model model, TypeNameResolver typeNames)
    {
        // A record that is only received is built by the serializer, not by a caller, and what
        // a request may leave out says nothing about it.
        if (directions == TypeDirections.Received || !TypeShapes.IsOptionalIn(field, TypeDirections.Sent))
            return null;

        // A member of a type parameter has no default (#301). T? of an unconstrained T is T
        // itself where T is a value type, so "= null" does not compile (CS1750). "= default" with
        // a rule that leaves the default out would drop a 0 or a false the caller gave, and the
        // server would put its own value there. Without a default the caller always gives the
        // value, and it is sent as given, null included.
        if (field.Type is TypeParameterRef)
            return null;

        if (field.IsNullable)
            return new Default("null", IsLeftOutWhenNull: true);

        if (field.DefaultValue is not { } constant || !UrlValue.IsValueType(field.Type, model))
            return null;

        var received = directions != TypeDirections.Sent;
        if (received && field.MayBeOmittedByServer && !IsTypeDefault(constant))
            return null;

        return Literal(constant, field.Type, model, typeNames) is { } literal ? new Default(literal, IsLeftOutWhenNull: false) : null;
    }

    /// <summary>Whether the constant is what the type has without any value: zero, false, the null character.</summary>
    private static bool IsTypeDefault(object constant) => constant switch
    {
        bool flag => !flag,
        char character => character == '\0',
        string => false,
        IConvertible number => IsZero(number),
        _ => false,
    };

    private static bool IsZero(IConvertible number)
    {
        try
        {
            return number.ToDouble(CultureInfo.InvariantCulture) == 0;
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>The constant as a C# expression of the field's type, or null when it has none there.</summary>
    private static string? Literal(object constant, TypeRef type, Model model, TypeNameResolver typeNames)
    {
        switch (type)
        {
            case NamedTypeRef named when model.Types.OfType<EnumType>().FirstOrDefault(e => e.Id == named.Target) is { } enumType:
                if (constant is not IConvertible value || constant is string or bool)
                    return null;
                // The constant has the enum's underlying type; a ulong above long.MaxValue is no long.
                Int128 number = constant is ulong unsigned ? unsigned : value.ToInt64(CultureInfo.InvariantCulture);
                var name = typeNames.Resolve(enumType.Id);
                return enumType.Members.FirstOrDefault(m => enumType.NumberOf(m) == number) is { } member
                    ? $"{name}.{CSharpIdentifier.Escape(member.Name)}"
                    : $"({name}){number.ToString(CultureInfo.InvariantCulture)}";

            case PrimitiveRef { Kind: var kind }:
                return (kind, constant) switch
                {
                    (PrimitiveKind.Boolean, bool flag) => flag ? "true" : "false",
                    (PrimitiveKind.Byte or PrimitiveKind.SByte or PrimitiveKind.Int16 or PrimitiveKind.UInt16 or PrimitiveKind.Int32, IConvertible n) when IsInteger(n)
                        => n.ToInt64(CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    (PrimitiveKind.UInt32, IConvertible n) when IsInteger(n) => n.ToUInt64(CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "U",
                    (PrimitiveKind.Int64, IConvertible n) when IsInteger(n) => n.ToInt64(CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "L",
                    (PrimitiveKind.UInt64, IConvertible n) when IsInteger(n) => n.ToUInt64(CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "UL",
                    (PrimitiveKind.Single, IConvertible n) when IsNumber(n) && float.IsFinite(n.ToSingle(CultureInfo.InvariantCulture))
                        => n.ToSingle(CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture) + "f",
                    (PrimitiveKind.Double, IConvertible n) when IsNumber(n) && double.IsFinite(n.ToDouble(CultureInfo.InvariantCulture))
                        => n.ToDouble(CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture) + "d",
                    (PrimitiveKind.Decimal, IConvertible n) when IsNumber(n) => n.ToDecimal(CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "m",
                    _ => null,
                };

            default:
                return null;
        }
    }

    private static bool IsInteger(IConvertible value)
        => value.GetTypeCode() is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64;

    private static bool IsNumber(IConvertible value)
        => IsInteger(value) || value.GetTypeCode() is TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
}
