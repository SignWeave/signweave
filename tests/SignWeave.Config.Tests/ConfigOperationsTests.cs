using SignWeave.Core.Diagnostics;
using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>
/// #265, ADR 0039: what loading checks of <c>operations</c>, the lists of patterns of actions that
/// are queries or mutations whatever their HTTP method.
/// </summary>
public sealed class ConfigOperationsTests
{
    [Fact]
    public void Operations_Is_A_Known_Key_With_Its_Lists()
    {
        var config = ConfigLoader.Parse("""
            operations:
              queries:
                - MyApp.Api.ItemsController.Search
                - MyApp.Api.ReportsController.Preview*
              mutations:
                - MyApp.Api.InvitationsController.Accept
            """);

        Assert.Empty(config.Diagnostics);
        Assert.Equal(["MyApp.Api.ItemsController.Search", "MyApp.Api.ReportsController.Preview*"], config.Operations!.Queries);
        Assert.Equal(["MyApp.Api.InvitationsController.Accept"], config.Operations.Mutations);
    }

    [Theory]
    [InlineData("operations:\n")]
    [InlineData("operations:\n  queries:\n  mutations:\n")]
    [InlineData("operations:\n  queries: []\n")]
    public void An_Empty_Operations_Or_List_Has_No_Patterns(string yaml)
    {
        var operations = ConfigLoader.Parse(yaml).Operations;

        Assert.Empty(operations?.Queries ?? []);
        Assert.Empty(operations?.Mutations ?? []);
    }

    [Fact]
    public void An_Unknown_Key_Under_Operations_Is_SW5001()
    {
        var config = ConfigLoader.Parse("operations:\n  mutation:\n    - MyApp.Api.InvitationsController.Accept\n");

        var warning = Assert.Single(config.Diagnostics);
        Assert.Equal(DiagnosticCatalog.UnknownConfigKey, warning.Descriptor);
        Assert.Equal("operations.mutation", warning.Subject);
        Assert.Contains("Did you mean 'mutations'?", warning.Message);
    }

    [Fact]
    public void Operations_Under_A_Target_Is_SW5001_That_Says_It_Is_Top_Level()
    {
        var config = ConfigLoader.Parse("targets:\n  - name: typescript\n    operations:\n      queries: [MyApp.Api.ItemsController.Search]\n");

        var warning = Assert.Single(config.Diagnostics);
        Assert.Equal(DiagnosticCatalog.UnknownConfigKey, warning.Descriptor);
        Assert.Equal("targets[typescript].operations", warning.Subject);
        Assert.Contains("'operations' is a top-level key", warning.Message);
    }

    [Theory]
    [InlineData("operations: MyApp.Api.ItemsController.Search\n", "operations must be a mapping with the lists 'queries' and 'mutations'")]
    [InlineData("operations:\n  - MyApp.Api.ItemsController.Search\n", "operations must be a mapping with the lists 'queries' and 'mutations'")]
    [InlineData("operations:\n  queries: MyApp.Api.ItemsController.Search\n", "operations.queries must be a list of patterns")]
    [InlineData("operations:\n  mutations:\n    Accept: true\n", "operations.mutations must be a list of patterns")]
    [InlineData("operations:\n  queries:\n    - [A, B]\n", "operations.queries must be a list of patterns")]
    public void A_Value_That_Is_No_List_Of_Patterns_Fails_The_Load(string yaml, string message)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Empty_Entry_Fails_The_Load()
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("operations:\n  queries:\n    - \"\"\n"));
        Assert.StartsWith("operations.queries has an empty entry", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Same_Pattern_In_Both_Lists_Fails_The_Load()
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("""
            operations:
              queries: [MyApp.Api.ItemsController.Search]
              mutations: [MyApp.Api.ItemsController.Search]
            """));

        Assert.Equal(
            "'MyApp.Api.ItemsController.Search' is listed in operations.queries and in operations.mutations; an action is a query or a mutation. Keep one of the two entries.",
            error.Message);
    }

    [Fact]
    public void A_Pattern_Listed_Twice_In_One_List_Is_SW5002()
    {
        var config = ConfigLoader.Parse("""
            operations:
              mutations:
                - MyApp.Api.InvitationsController.Accept
                - MyApp.Api.InvitationsController.Accept
            """);

        var warning = Assert.Single(config.Diagnostics);
        Assert.Equal(DiagnosticCatalog.IneffectiveConfigKey, warning.Descriptor);
        Assert.Equal("operations.mutations[MyApp.Api.InvitationsController.Accept]", warning.Subject);
    }
}
