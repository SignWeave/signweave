using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// A dictionary in a query or a form (#290), written as ASP.NET Core's model binding reads it:
/// one indexed pair per entry, <c>map[0].Key=…&amp;map[0].Value=…</c>, which carries every key,
/// and <c>map=</c> for an empty dictionary (<c>DictionaryBindingTests</c>).
/// </summary>
internal static class Dictionaries
{
    /// <summary>
    /// The helper that turns a dictionary into its query entries; no C# name has a <c>$</c>.
    /// </summary>
    public const string EntriesDeclaration = """
        /**
         * A dictionary as ASP.NET Core's model binding reads it from a query or a form: one indexed
         * pair per entry, name[0].Key and name[0].Value, which carry any key; a value that is a
         * collection repeats name[0].Value. An empty dictionary is the name with an empty value, which
         * model binding reads as an empty one. What is sent for no dictionary at all, missing says:
         * nothing ("skip"), an empty one ("empty": the server holds no null there, and would fill the
         * dictionary with the other keys), or a RangeError, as for an empty one ("refuse": the server
         * refuses the request without an entry). An empty key throws a RangeError too: the server
         * fails on it.
         */
        function entries$<V>(
            name: string,
            dictionary: { readonly [key: string]: V } | null | undefined,
            missing: "skip" | "empty" | "refuse",
            key: (key: string) => string,
            value: (value: V, name: string) => string | readonly string[],
        ): Record<string, string | readonly string[]> {
            const pairs: Record<string, string | readonly string[]> = {};
            const entries = dictionary == null ? [] : Object.entries(dictionary);
            if (entries.length === 0 && missing === "refuse")
                throw new RangeError(`The dictionary '${name}' must not be empty: the server refuses a request without an entry.`);
            if (dictionary == null && missing === "skip")
                return pairs;
            if (entries.length === 0)
                pairs[name] = "";
            entries.forEach(([k, v], i) => {
                const text = key(k);
                if (text === "")
                    throw new RangeError(`The dictionary '${name}' has an empty key, which the server cannot read.`);
                pairs[`${name}[${i}].Key`] = text;
                pairs[`${name}[${i}].Value`] = value(v, `${name}[${k}]`);
            });
            return pairs;
        }


        """;

    /// <summary>The helper that appends query entries to a <c>FormData</c>.</summary>
    public const string AppendAllDeclaration = """
        /** Appends entries as entries$ gives them to a form: one field per value. */
        function appendAll$(data: FormData, entries: Record<string, string | readonly string[]>): void {
            for (const [key, value] of Object.entries(entries))
                for (const item of typeof value === "string" ? [value] : value) data.append(key, item);
        }


        """;

    /// <summary>
    /// The call of <c>entries$</c> for a dictionary.
    /// </summary>
    /// <param name="name">The key of the dictionary, as a TypeScript expression.</param>
    /// <param name="value">The dictionary, which may be null or undefined at run time.</param>
    /// <param name="map">The dictionary's type.</param>
    /// <param name="missing">What is sent for no dictionary: <c>skip</c>, <c>empty</c> or <c>refuse</c>.</param>
    /// <param name="lookups">The enum lookups of the file.</param>
    public static string Entries(string name, string value, MapTypeRef map, string missing, EnumMemberLookups lookups)
    {
        // A key of the client's dictionary is a string already; an enum's is looked up by name.
        var keyText = lookups.ValueText(map.Key, "k");
        var key = keyText == "String(k)" ? "(k) => k" : $"(k) => {keyText}";
        // A value that is null is sent empty, which model binding reads as null. A collection
        // that is empty has no representation: the server refuses the entry (#275).
        var text = FlatValues.ElementOf(map.Value) is { } element
            ? $"(v, n) => nonEmpty$(n, v).map((e) => e == null ? \"\" : {lookups.ValueText(element, "e")})"
            : $"(v) => v == null ? \"\" : {lookups.ValueText(map.Value, "v")}";
        return $"entries$({name}, {value}, \"{missing}\", {key}, {text})";
    }

    /// <summary>
    /// What is sent for a dictionary that is not there: an empty one for a parameter, where
    /// model binding would otherwise read the other keys into it; nothing for a member.
    /// </summary>
    public static string Missing(bool isParameter, bool refusedWithoutKey)
        => refusedWithoutKey && isParameter ? "refuse" : isParameter ? "empty" : "skip";

    /// <summary>Whether the model sends a dictionary: anywhere, or with <paramref name="inForm"/> in a form or outside one.</summary>
    public static bool Used(Model model, bool? inForm)
        => model.Rest.SelectMany(r => r.Operations).Any(op =>
            (inForm != true && op.Parameters.Any(p => p.Location == RestParameterLocation.Query && !p.MembersInForm && p.Type is MapTypeRef))
            || op.Parameters.Any(p => (inForm is null || inForm == p.MembersInForm) && p.QueryMembers is { } members && Maps(members).Any())
            || (inForm != false && op.Form is { IsRaw: false } form && form.Fields.Any(f => f.Type is MapTypeRef || (f.Members is { } members && Maps(members).Any()))));

    /// <summary>Whether the model sends a dictionary whose values are collections, which refuses an empty one.</summary>
    public static bool WithCollectionValues(Model model)
        => model.Rest.SelectMany(r => r.Operations).Any(op =>
            op.Parameters.Any(p => (p.Location == RestParameterLocation.Query && p.Type is MapTypeRef { Value: ArrayTypeRef or ListTypeRef })
                || (p.QueryMembers is { } members && Maps(members).Any(m => m.Value is ArrayTypeRef or ListTypeRef)))
            || (op.Form is { IsRaw: false } form && form.Fields.Any(f => f.Type is MapTypeRef { Value: ArrayTypeRef or ListTypeRef }
                || (f.Members is { } members && Maps(members).Any(m => m.Value is ArrayTypeRef or ListTypeRef)))));

    private static IEnumerable<MapTypeRef> Maps(IReadOnlyList<RestQueryMember> members)
        => members.SelectMany(m => m.Members is { } nested ? Maps(nested) : m.Type is MapTypeRef map ? [map] : []);
}
