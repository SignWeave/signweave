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
    // An action, as operations patterns name it: the controller's full name and the method's (#265)
    [InlineData("MyApp.Api.ItemsController.Search", "MyApp.Api.ItemsController.Search", true)]
    [InlineData("MyApp.Api.ItemsController.Search", "MyApp.Api.ItemsController.SearchAsync", false)]
    [InlineData("MyApp.Api.ReportsController.Preview*", "MyApp.Api.ReportsController.PreviewTotals", true)]
    [InlineData("MyApp.Api.ReportsController.Preview*", "MyApp.Api.ReportsController.Preview", true)]
    [InlineData("MyApp.Api.ReportsController.Preview*", "MyApp.Api.ReportsController.Run", false)]
    [InlineData("MyApp.Api.ReportsController.*", "MyApp.Api.ReportsController.Run", true)]
    [InlineData("MyApp.Api.*.Search", "MyApp.Api.ItemsController.Search", true)]
    [InlineData("MyApp.Api.*Controller.Search*", "MyApp.Api.ItemsController.SearchAsync", true)]
    [InlineData("MyApp.Api.**", "MyApp.Api.Admin.UsersController.Delete", true)]
    [InlineData("MyApp.**.Delete", "MyApp.Api.Admin.UsersController.Delete", true)]
    // "*" never crosses a dot: a namespace and "*" names a type, no action
    [InlineData("MyApp.Api.*", "MyApp.Api.ItemsController.Search", false)]
    [InlineData("MyApp.Api.ItemsController", "MyApp.Api.ItemsController.Search", false)]
    public void Matches_Returns_Expected(string pattern, string value, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.Matches(pattern, value));
    }
}
