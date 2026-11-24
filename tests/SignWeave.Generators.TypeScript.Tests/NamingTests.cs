using System.Text.Json;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Tests;

/// <summary>
/// #126: a property name in the TypeScript types is the wire name System.Text.Json writes. The
/// real naming policies are the reference, so the tests cannot drift from them.
/// </summary>
public sealed class NamingTests
{
    public static TheoryData<string> Names => new()
    {
        // Leading acronyms, the case the old implementation got wrong.
        "IPAddress", "URLs", "XMLHttpRequest", "HTTPResponse", "IOStream", "ID", "UI", "ETag", "SHA512Hash",
        // Ordinary names.
        "Id", "OrderId", "PascalCaseName", "camelCaseName", "eTag", "iOS", "A", "a", "Ab", "AB", "ABc", "aB",
        // Digits, separators, spaces and other characters.
        "Address2Line", "Mixed123ABCdef", "x1Y2", "_Foo", "__Private", "Foo_Bar", "foo-bar", "Hello World", " Leading",
        "Trailing ", "With  TwoSpaces", "ABC???def", "ÉcoleÄrzte", "Ünïcödé", "ß", "ALLCAPS",
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void CamelCase_Is_What_System_Text_Json_Writes(string name)
        => Assert.Equal(JsonNamingPolicy.CamelCase.ConvertName(name), Naming.Apply(name, NamingConvention.CamelCase));

    [Theory]
    [MemberData(nameof(Names))]
    public void SnakeCase_Is_What_System_Text_Json_Writes(string name)
        => Assert.Equal(JsonNamingPolicy.SnakeCaseLower.ConvertName(name), Naming.Apply(name, NamingConvention.SnakeCase));

    [Theory]
    [MemberData(nameof(Names))]
    public void KebabCase_Is_What_System_Text_Json_Writes(string name)
        => Assert.Equal(JsonNamingPolicy.KebabCaseLower.ConvertName(name), Naming.Apply(name, NamingConvention.KebabCase));

    [Theory]
    [MemberData(nameof(Names))]
    public void ScreamingSnakeCase_Is_What_System_Text_Json_Writes(string name)
        => Assert.Equal(JsonNamingPolicy.SnakeCaseUpper.ConvertName(name), Naming.Apply(name, NamingConvention.ScreamingSnakeCase));

    [Theory]
    [MemberData(nameof(Names))]
    public void ScreamingKebabCase_Is_What_System_Text_Json_Writes(string name)
        => Assert.Equal(JsonNamingPolicy.KebabCaseUpper.ConvertName(name), Naming.Apply(name, NamingConvention.ScreamingKebabCase));

    [Fact]
    public void Every_Policy_Agrees_With_System_Text_Json_On_Generated_Names()
    {
        // The same names on every run: letters in both cases, digits and the characters the
        // policies treat specially. Beyond ASCII: accented letters, a titlecase letter (ǅ), a
        // letter without case (中), a letter number (Ⅷ), a digit of another script (٣), a
        // no-break space, and the two halves of a surrogate pair (𝐀).
        const string Alphabet = "ABCXYZabcxyz0189 _-?Ééǅ中Ⅷ٣ 𝐀";
        var random = new Random(126);
        var policies = new (JsonNamingPolicy Reference, NamingConvention Convention)[]
        {
            (JsonNamingPolicy.CamelCase, NamingConvention.CamelCase),
            (JsonNamingPolicy.SnakeCaseLower, NamingConvention.SnakeCase),
            (JsonNamingPolicy.KebabCaseLower, NamingConvention.KebabCase),
            (JsonNamingPolicy.SnakeCaseUpper, NamingConvention.ScreamingSnakeCase),
            (JsonNamingPolicy.KebabCaseUpper, NamingConvention.ScreamingKebabCase),
        };

        for (var i = 0; i < 5000; i++)
        {
            var name = string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => Alphabet[random.Next(Alphabet.Length)]));
            foreach (var (reference, convention) in policies)
                Assert.True(reference.ConvertName(name) == Naming.Apply(name, convention), $"{convention} of \"{name}\": expected \"{reference.ConvertName(name)}\", got \"{Naming.Apply(name, convention)}\".");
        }
    }

    [Fact]
    public void A_Name_As_Written_Stays_And_PascalCase_Raises_The_First_Letter()
    {
        Assert.Equal("IPAddress", Naming.Apply("IPAddress", NamingConvention.AsWritten));
        Assert.Equal("OrderId", Naming.Apply("orderId", NamingConvention.PascalCase));
    }
}
