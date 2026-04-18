using Xunit;

namespace SignWeave.Config.Tests;

public sealed class GlobMatcherTests
{
    [Theory]
    // Literal matches
    [InlineData("Foo", "Foo", true)]
    [InlineData("Foo", "Bar", false)]
    [InlineData("MyApp.Foo", "MyApp.Foo", true)]
    // * — single-segment wildcard
    [InlineData("MyApp.*", "MyApp.Foo", true)]
    [InlineData("MyApp.*", "MyApp.Foo.Nested", false)]
    [InlineData("*.Foo", "MyApp.Foo", true)]
    [InlineData("*.Foo", "MyApp.Nested.Foo", false)]
    // ** — cross-segment wildcard
    [InlineData("MyApp.**", "MyApp.Foo", true)]
    [InlineData("MyApp.**", "MyApp.Foo.Nested", true)]
    [InlineData("MyApp.**", "MyApp", true)]
    [InlineData("**.Foo", "MyApp.Nested.Foo", true)]
    [InlineData("**.Foo", "Foo", true)]
    [InlineData("**.Foo", "MyApp.Bar", false)]
    // Internal double-star
    [InlineData("MyApp.**.Internal.*", "MyApp.A.B.Internal.Baz", true)]
    [InlineData("MyApp.**.Internal.*", "MyApp.Internal.Baz", true)]
    [InlineData("MyApp.**.Internal.*", "MyApp.Internal", false)]
    // Case sensitivity
    [InlineData("MyApp.*", "myapp.Foo", false)]
    public void Matches_Returns_Expected(string pattern, string value, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.Matches(pattern, value));
    }
}
