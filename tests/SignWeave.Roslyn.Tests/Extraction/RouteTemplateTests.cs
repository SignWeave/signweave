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

    [Theory]
    [InlineData("{id}", "")]
    [InlineData("{id:int}", "int")]
    [InlineData("{id:int:min(1)?}", "int|min(1)")]
    [InlineData("{id:range(1,9)=3}", "range(1,9)")]
    [InlineData("{code:regex(^a=b?$)}", "regex(^a=b?$)")]
    [InlineData("{code:regex(a:int):alpha}", "regex(a:int)|alpha")]
    [InlineData("{id=int}", "")]
    [InlineData("{*path:minlength(1)}", "minlength(1)")]
    public void Reads_The_Constraints_Of_A_Placeholder(string template, string expected)
        => Assert.Equal(expected, string.Join("|", Assert.Single(RouteTemplate.Parse(template)).Constraints ?? []));

    [Theory]
    // The enum has the members Open = 1 and Closed = 2.
    // Only the numbers pass.
    [InlineData("{id:int}", "Number")]
    [InlineData("{id:long}", "Number")]
    [InlineData("{id:decimal}", "Number")]
    [InlineData("{id:double}", "Number")]
    [InlineData("{id:float}", "Number")]
    [InlineData("{id:min(1)}", "Number")]
    [InlineData("{id:max(9)}", "Number")]
    [InlineData("{id:range(1,9)}", "Number")]
    [InlineData("{id:required:int?}", "Number")]
    [InlineData("{id:INT=1}", "Number")]
    [InlineData("{id:maxlength(1)}", "Number")]
    [InlineData("{id:length(1)}", "Number")]
    [InlineData("{id:regex(^[[0-9]]+$)}", "Number")]
    [InlineData(@"{id:regex(^\d{{1}}$)}", "Number")]
    // Only the names pass.
    [InlineData("{id:alpha}", "Name")]
    [InlineData("{id:minlength(2)}", "Name")]
    [InlineData("{id:length(4,6)}", "Name")]
    [InlineData("{id:regex(^[[A-Z]])}", "Name")]
    // A pattern is matched without regard to case, as the framework matches it.
    [InlineData("{id:regex(^[[oc]])}", "Name")]
    // Both pass, neither passes, or it differs from member to member: the constraints do not decide.
    [InlineData("{id}", "Either")]
    [InlineData("{id:minlength(1):maxlength(9)}", "Either")]
    [InlineData("{id:required}", "Either")]
    [InlineData("{id:guid}", "Either")]
    [InlineData("{id:alpha:int}", "Either")]
    [InlineData("{id:regex(^open$)}", "Either")]
    [InlineData("{id:max(1)}", "Either")]
    [InlineData("{id=int}", "Either")]
    // Not known: a constraint of the application's own, a pattern that is no pattern, a missing argument.
    [InlineData("{id:slug}", "Either")]
    [InlineData("{id:regex(()}", "Either")]
    [InlineData("{id:min}", "Either")]
    public void Tells_Which_Form_Of_An_Enum_Passes_The_Constraints(string template, string expected)
        => Assert.Equal(expected, RouteConstraints.EnumForm(Assert.Single(RouteTemplate.Parse(template)), [("Open", 1), ("Closed", 2)]).ToString());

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
