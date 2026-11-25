using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>#85: what loading checks of a target's <c>renames</c>, and how a type is found by a key.</summary>
public sealed class ConfigRenamesTests
{
    private static SignWeaveConfig Parse(string entries)
        => ConfigLoader.Parse("targets:\n  - name: typescript\n    renames:\n" + entries);

    [Fact]
    public void Renames_Is_A_Known_Key_With_Its_Entries()
    {
        var config = Parse("      MyApp.Contracts.OrderDto: Order\n      \"MyApp.Contracts.Page<T>\": Paged\n");

        Assert.DoesNotContain(config.Diagnostics, d => d.Code == "SW5001");
        var target = config.FindTarget("typescript")!;
        Assert.Equal(("MyApp.Contracts.OrderDto", "Order"), target.RenameOf("MyApp.Contracts.OrderDto"));
        Assert.Equal(("MyApp.Contracts.Page<T>", "Paged"), target.RenameOf("MyApp.Contracts.Page"));
        Assert.Null(target.RenameOf("MyApp.Contracts.Order"));
    }

    [Fact]
    public void An_Empty_Renames_Key_Has_No_Entries()
        => Assert.Empty(Parse("").FindTarget("typescript")!.Renames);

    [Theory]
    [InlineData("A.Outer+Inner", "A.Outer.Inner")]
    [InlineData("A.Page`1", "A.Page")]
    [InlineData("A.Outer<T>.Inner<Dictionary<K, V>>", "A.Outer.Inner")]
    [InlineData(" A.Item ", "A.Item")]
    public void A_Key_Names_A_Type_As_The_Filters_Do(string key, string name)
        => Assert.Equal(name, TargetConfig.TypeNameKey(key));

    [Theory]
    [InlineData("      MyApp.*: X\n", "targets[typescript].renames: 'MyApp.*' is a pattern; a rename names one type by its full name")]
    [InlineData("      MyApp.Order:\n", "targets[typescript].renames: 'MyApp.Order' has no new name;")]
    [InlineData("      MyApp.Outer+Inner: A\n      MyApp.Outer.Inner: B\n", "targets[typescript].renames: 'MyApp.Outer+Inner' and 'MyApp.Outer.Inner' name the same type, MyApp.Outer.Inner; keep one of them.")]
    public void A_Key_Or_A_Name_That_Says_Nothing_Fails_The_Load(string entries, string message)
    {
        var ex = Assert.Throws<ConfigException>(() => Parse(entries));

        Assert.StartsWith(message, ex.Message, StringComparison.Ordinal);
    }
}
