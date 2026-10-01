using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Which enum members the .NET client must annotate with <c>[JsonStringEnumMemberName]</c> (ADR 0023)
/// so that whichever converter writes the member — the options converter, a type-level or a
/// property-level one — uses the server's name.
/// </summary>
internal static class EnumMemberNames
{
    /// <param name="member">The member.</param>
    /// <param name="enumType">Its enum.</param>
    /// <param name="optionsConvertEnums">Whether the client's options carry the string-enum converter.</param>
    /// <returns>The name to annotate, or null when the converter already produces it.</returns>
    public static string? For(EnumMember member, EnumType enumType, bool optionsConvertEnums)
        => member.ExplicitWireName
            // A type-level naming policy (a converter subclass) can't be expressed by the client's
            // type-level attribute, which writes names as written; spell those names out.
            ?? (enumType.WireFormat is StringEnumWireFormat && !optionsConvertEnums && member.WireName != member.Name
                ? member.WireName
                : null);

    /// <summary>True when the client needs <c>[JsonStringEnumMemberName]</c> (System.Text.Json 9 or later).</summary>
    public static bool AnyIn(Model model)
        => model.Types.OfType<EnumType>().Any(e => e.Members.Any(m => For(m, e, model.Serialization.Rest.StringEnumsEnabled) is not null));
}
