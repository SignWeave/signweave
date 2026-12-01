using SignWeave.Cli.Commands;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Cli.Tests;

/// <summary>
/// ADR 0039: <c>inspect --explain &lt;name&gt;</c> finds an action also by the name an
/// <c>operations</c> pattern and SW5007 give it, the controller that serves it and the method,
/// which for an inherited action is not the class that declares it.
/// </summary>
public sealed class InspectNarrowingTests
{
    private static ExplainedSymbol Action(string symbol, params string[] controllers) => new()
    {
        Kind = "action",
        Symbol = symbol,
        Status = "generated",
        Rule = "Inherited",
        Because = "…",
        Operations = controllers.Select(c => new ExplainedOperation { Controller = c, Method = "POST", Kind = "mutation", Rule = "Default", Because = "…" }).ToList(),
    };

    private static readonly FilterExplanation Explanation = new("typescript", "typescript",
    [
        // An inherited action, served under two controllers, and two overloads of it.
        Action("App.Api.ListingController.Search", "App.Api.ItemsController", "App.Api.OrdersController"),
        Action("App.Api.ListingController.Search", "App.Api.ItemsController", "App.Api.OrdersController"),
        Action("App.Api.ItemsController.Get", "App.Api.ItemsController"),
        new ExplainedSymbol { Kind = "controller", Symbol = "App.Api.ItemsController", Status = "generated", Rule = "Default", Because = "…" },
    ]);

    [Theory]
    [InlineData("ItemsController.Search", 2)]
    [InlineData("App.Api.OrdersController.Search", 2)]
    [InlineData("App.Api.ItemsController.*", 3)]
    [InlineData("ListingController.Search", 2)]
    [InlineData("OrdersController.Get", 0)]
    public void An_Action_Is_Found_By_The_Controller_That_Serves_It(string filter, int count)
        => Assert.Equal(count, InspectCommand.Narrowed(Explanation, filter).Symbols.Count(s => s.Kind == "action"));
}
