using SignWeave.Routing;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>#153: the placeholder syntax of ASP.NET Core route templates, read in one place.</summary>
public sealed class RouteTemplateTests
{
    /// <summary>Literal parts in quotes; parameters as their name plus <c>*</c> (catch-all), <c>?</c> (optional), <c>=</c> (default).</summary>
    private static string Describe(string template)
        => string.Join(" ", RouteTemplate.Parse(template).Select(p => p.ParameterName is null
            ? $"'{p.Text}'"
            : p.ParameterName + (p.IsCatchAll ? "*" : "") + (p.IsOptional ? "?" : "") + (p.HasDefault ? "=" : "")));

    [Theory]
    [InlineData("", "")]
    [InlineData("orders", "'orders'")]
    [InlineData("orders/{id}", "'orders/' id")]
    [InlineData("{id}/note", "id '/note'")]
    [InlineData("{id:guid}/lines/{line:int:min(1)}", "id '/lines/' line")]
    [InlineData("opt/{id?}", "'opt/' id?")]
    [InlineData("opt/{id:int?}", "'opt/' id?")]
    [InlineData("def/{page=1}", "'def/' page=")]
    [InlineData("def/{page:int=1}", "'def/' page=")]
    [InlineData("files/{*path}", "'files/' path*")]
    [InlineData("files/{**path}", "'files/' path*")]
    [InlineData("files/{*path:minlength(1)}", "'files/' path*")]
    [InlineData("files/{**path=index.html}", "'files/' path*=")]
    [InlineData("{name}.{ext?}", "name '.' ext?")]
    public void Splits_A_Template_Into_Literals_And_Placeholders(string template, string expected)
        => Assert.Equal(expected, Describe(template));

    [Theory]
    // An "=" or "?" inside a constraint's arguments is not a default or an optional marker.
    [InlineData("{code:regex(^a=b$)}", "code")]
    [InlineData("{code:regex(^ab?$)}", "code")]
    // Doubled braces are literal braces, inside a constraint and in literal text.
    [InlineData(@"{zip:regex(^\d{{5}}$)}/x", "zip '/x'")]
    [InlineData("a{{b}}c/{id}", "'a{{b}}c/' id")]
    public void Reads_Constraint_Arguments_And_Escaped_Braces(string template, string expected)
        => Assert.Equal(expected, Describe(template));

    [Fact]
    public void A_Placeholder_Keeps_Its_Text_As_Written()
    {
        var part = Assert.Single(RouteTemplate.Parse("{**rest:minlength(1)=x}"));

        Assert.Equal("{**rest:minlength(1)=x}", part.Text);
        Assert.Equal("rest", part.ParameterName);
    }

    [Fact]
    public void An_Unclosed_Brace_Is_Literal_Text()
        => Assert.Equal("'orders/{id'", Describe("orders/{id"));
}
