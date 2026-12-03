using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// What the client's serializer needs to read the numbers the server writes (ADR 0042). A
/// number the server writes as a string is read with <c>AllowReadingFromString</c>, and a
/// <c>double</c> or <c>float</c> it writes as a string can be <c>"NaN"</c> or an infinity, which
/// takes <c>AllowNamedFloatingPointLiterals</c>, as does a format with named literals alone.
/// The client still writes plain numbers, which the server always reads.
/// </summary>
internal static class NumberHandlings
{
    private const string Type = "global::System.Text.Json.Serialization.JsonNumberHandling";

    [Flags]
    private enum Client
    {
        None = 0,
        AllowReadingFromString = 1,
        AllowNamedFloatingPointLiterals = 4,
    }

    /// <summary>
    /// The <c>JsonNumberHandling</c> expression the client's options or a property need to read
    /// numbers in <paramref name="format"/>; null for plain numbers, which need nothing.
    /// </summary>
    public static string? Expression(NumberWireFormat format) => Render(ClientOf(format));

    /// <summary>
    /// The expression for a <c>[JsonNumberHandling]</c> on a property whose numbers are in
    /// <paramref name="field"/>, where the options, set for <paramref name="options"/>, do not
    /// read them all; null where they do. The attribute replaces the options for its property,
    /// so it has every flag the property needs.
    /// </summary>
    public static string? PropertyExpression(NumberWireFormat field, NumberWireFormat options)
    {
        var needed = ClientOf(field);
        return (needed & ~ClientOf(options)) == Client.None ? null : Render(needed);
    }

    private static Client ClientOf(NumberWireFormat format)
    {
        var flags = Client.None;
        if ((format & NumberWireFormat.String) != 0)
            flags |= Client.AllowReadingFromString | Client.AllowNamedFloatingPointLiterals;
        if ((format & NumberWireFormat.NamedFloatingPointLiterals) != 0)
            flags |= Client.AllowNamedFloatingPointLiterals;
        return flags;
    }

    private static string? Render(Client flags)
    {
        if (flags == Client.None)
            return null;
        var names = new List<string>();
        if ((flags & Client.AllowReadingFromString) != 0)
            names.Add(Type + ".AllowReadingFromString");
        if ((flags & Client.AllowNamedFloatingPointLiterals) != 0)
            names.Add(Type + ".AllowNamedFloatingPointLiterals");
        return string.Join(" | ", names);
    }
}
