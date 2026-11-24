using System.Globalization;
using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.WireNaming;

/// <summary>
/// Applies a naming policy to a C# name the way System.Text.Json does, so that a wire name
/// SignWeave derives is the one the server writes (#126). The extractor (enum wire names) and
/// the TypeScript adapter (property names) share it; it is a source file, not public API.
/// </summary>
/// <remarks>
/// The camelCase and the separator algorithms are ports of <c>JsonCamelCaseNamingPolicy</c> and
/// <c>JsonSeparatorNamingPolicy</c> from dotnet/runtime (System.Text.Json), Copyright (c) .NET
/// Foundation and Contributors, used under the MIT license; its text is in
/// <c>THIRD-PARTY-NOTICES.md</c>. They are not simplifications: a run of capitals
/// is treated as one word, so <c>IPAddress</c> is <c>ipAddress</c> and <c>ip_address</c>, not
/// <c>iPAddress</c> and <c>i_p_address</c>. The tests compare them with the real policies.
/// </remarks>
internal static class JsonNaming
{
    public static string Apply(string name, NamingConvention convention)
    {
        if (string.IsNullOrEmpty(name))
            return name;

        return convention switch
        {
            NamingConvention.CamelCase => CamelCase(name),
            // System.Text.Json has no PascalCase policy; a C# name is taken to be PascalCase already.
            NamingConvention.PascalCase => char.ToUpperInvariant(name[0]) + name[1..],
            NamingConvention.SnakeCase => Separated(name, '_', lowercase: true),
            NamingConvention.KebabCase => Separated(name, '-', lowercase: true),
            NamingConvention.ScreamingSnakeCase => Separated(name, '_', lowercase: false),
            NamingConvention.ScreamingKebabCase => Separated(name, '-', lowercase: false),
            _ => name,
        };
    }

    /// <summary><c>JsonNamingPolicy.CamelCase</c>.</summary>
    private static string CamelCase(string name)
    {
        if (!char.IsUpper(name[0]))
            return name;

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i == 1 && !char.IsUpper(chars[i]))
                break;

            var hasNext = i + 1 < chars.Length;

            // Stop when the next character is already lowercase: it starts the rest of a word
            // whose first letter is the current one.
            if (i > 0 && hasNext && !char.IsUpper(chars[i + 1]))
            {
                // Before a space the current character still belongs to the run of capitals.
                if (chars[i + 1] == ' ')
                    chars[i] = char.ToLowerInvariant(chars[i]);
                break;
            }

            chars[i] = char.ToLowerInvariant(chars[i]);
        }
        return new string(chars);
    }

    private enum State
    {
        NotStarted,
        UppercaseLetter,
        LowercaseLetterOrDigit,
        SpaceSeparator,
    }

    /// <summary><c>JsonNamingPolicy.SnakeCaseLower</c>, <c>KebabCaseLower</c>, <c>SnakeCaseUpper</c> and <c>KebabCaseUpper</c>.</summary>
    private static string Separated(string name, char separator, bool lowercase)
    {
        var result = new StringBuilder(name.Length + name.Length / 5);
        var state = State.NotStarted;

        for (var i = 0; i < name.Length; i++)
        {
            var current = name[i];
            var category = char.GetUnicodeCategory(current);

            switch (category)
            {
                case UnicodeCategory.UppercaseLetter:
                    switch (state)
                    {
                        case State.LowercaseLetterOrDigit:
                        case State.SpaceSeparator:
                            // A capital after lowercase letters or spaces starts a new word.
                            result.Append(separator);
                            break;

                        case State.UppercaseLetter:
                            // Inside a run of capitals, only the one before a lowercase letter
                            // starts a new word: HTTPResponse is http_response.
                            if (i + 1 < name.Length && char.IsLower(name[i + 1]))
                                result.Append(separator);
                            break;
                    }

                    result.Append(lowercase ? char.ToLowerInvariant(current) : current);
                    state = State.UppercaseLetter;
                    break;

                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.DecimalDigitNumber:
                    // Spaces between words become one separator.
                    if (state is State.SpaceSeparator)
                        result.Append(separator);

                    result.Append(!lowercase && category is UnicodeCategory.LowercaseLetter ? char.ToUpperInvariant(current) : current);
                    state = State.LowercaseLetterOrDigit;
                    break;

                case UnicodeCategory.SpaceSeparator:
                    // Spaces at the start and the end are dropped.
                    if (state != State.NotStarted)
                        state = State.SpaceSeparator;
                    break;

                default:
                    // Anything else, the separator itself included, is written as it is and
                    // starts over: ABC???def is abc???def.
                    result.Append(current);
                    state = State.NotStarted;
                    break;
            }
        }

        return result.ToString();
    }
}
