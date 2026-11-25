using SignWeave.Core.IR;
using SignWeave.WireNaming;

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
    /// <param name="rest">The REST settings: whether the client's options carry the string-enum converter, and its naming policy.</param>
    /// <returns>The name to annotate, or null when the converter already produces it.</returns>
    public static string? For(EnumMember member, EnumType enumType, JsonContext rest)
    {
        if (member.ExplicitWireName is { } explicitName)
            return explicitName;
        if (enumType.WireFormat is not StringEnumWireFormat)
            return null;

        // What the client writes without the attribute: the name under the policy of its options
        // converter, or the name as written from its type-level attribute. An enum with a naming
        // policy of its own differs from that: one from a converter subclass on the enum, or from
        // a JsonStringEnumConverter<T> in the backend's options (#233). Spell those names out.
        var written = rest.StringEnumsEnabled ? JsonNaming.Apply(member.Name, rest.DefaultEnumNaming) : member.Name;
        return member.WireName != written ? member.WireName : null;
    }

    /// <summary>
    /// The name to annotate for the options of every connection that writes the enum (ADR 0036):
    /// the REST client's for an enum controllers use, a hub connection's for one hubs use. Both
    /// write an enum they share alike on the server, so one explicit name is right for both.
    /// </summary>
    public static string? For(EnumMember member, EnumType enumType, Model model)
    {
        var contexts = new List<JsonContext>();
        if (enumType.Surfaces != JsonSurfaces.Hubs)
            contexts.Add(model.Serialization.Rest);
        if (enumType.Surfaces.HasFlag(JsonSurfaces.Hubs))
            contexts.Add(model.Serialization.SignalR);
        return contexts.Select(c => For(member, enumType, c)).FirstOrDefault(name => name is not null);
    }

    /// <summary>True when the client needs <c>[JsonStringEnumMemberName]</c> (System.Text.Json 9 or later).</summary>
    public static bool AnyIn(Model model)
        => model.Types.OfType<EnumType>().Any(e => e.Members.Any(m => For(m, e, model) is not null));
}
