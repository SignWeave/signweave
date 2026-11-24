using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>#122, ADR 0022: a config target is a consumer that uses an adapter.</summary>
public sealed class ConsumerConfigTests
{
    [Fact]
    public void Adapter_Defaults_To_The_Name()
    {
        var target = Assert.Single(ConfigLoader.Parse("targets:\n  - name: vue\n").Targets);

        Assert.Equal("vue", target.ResolvedAdapter);
    }

    [Fact]
    public void Two_Consumers_Can_Share_An_Adapter()
    {
        var config = ConfigLoader.Parse("targets:\n  - name: web\n    adapter: vue\n  - name: admin\n    adapter: vue\n");

        Assert.Equal(["vue", "vue"], config.Targets.Select(t => t.ResolvedAdapter));
        Assert.Equal("admin", config.FindTarget("admin")!.Name);
    }

    [Fact]
    public void A_Name_That_Is_Not_An_Adapter_Needs_An_Adapter()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: web\n"));

        Assert.Contains("'web'", ex.Message);
        Assert.Contains("adapter", ex.Message);
    }

    [Fact]
    public void An_Unknown_Adapter_Is_Rejected()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: web\n    adapter: angular\n"));

        Assert.Contains("'angular'", ex.Message);
    }

    [Fact]
    public void A_Consumer_Named_After_An_Adapter_Uses_That_Adapter()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: vue\n    adapter: react\n"));

        Assert.Contains("'vue'", ex.Message);
        Assert.Contains("named after an adapter", ex.Message);
    }

    [Fact]
    public void An_Unknown_Adapter_Gets_A_Suggestion()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: web\n    adapter: Vue\n"));

        Assert.Contains("Did you mean 'vue'?", ex.Message);
    }

    [Fact]
    public void Options_Are_Validated_By_The_Adapter_Not_The_Name()
    {
        var mod = ConfigLoader.Parse("targets:\n  - name: mod\n    adapter: dotnet\n    options:\n      rootNamespace: MyCompany.Mod\n");
        Assert.Equal("MyCompany.Mod", DotNetTargetOptions.From(mod.FindTarget("mod")).RootNamespace);

        var ex = Assert.Throws<ConfigException>(() =>
            ConfigLoader.Parse("targets:\n  - name: web\n    adapter: vue\n    options:\n      rootNamespace: X\n"));
        Assert.Contains("Known options for the vue adapter: restWrappers", ex.Message);
    }

    [Fact]
    public void An_Adapter_Id_Matches_Every_Consumer_Of_That_Adapter()
    {
        var attributes = new AttributeInfo { HasExclude = true, ExcludeTargets = ["vue"] };

        Assert.False(FilterResolver.Resolve(attributes, "T", target: null, targetName: "web", adapter: "vue").IsIncluded);
        Assert.False(FilterResolver.Resolve(attributes, "T", target: null, targetName: "admin", adapter: "vue").IsIncluded);
        Assert.True(FilterResolver.Resolve(attributes, "T", target: null, targetName: "mod", adapter: "dotnet").IsIncluded);
    }

    [Fact]
    public void A_Consumer_Name_Matches_Only_That_Consumer()
    {
        var attributes = new AttributeInfo { HasExclude = true, ExcludeTargets = ["admin"] };

        Assert.True(FilterResolver.Resolve(attributes, "T", target: null, targetName: "web", adapter: "vue").IsIncluded);
        Assert.False(FilterResolver.Resolve(attributes, "T", target: null, targetName: "admin", adapter: "vue").IsIncluded);
    }

    [Fact]
    public void Consumer_Rename_Beats_Adapter_Rename_Beats_Untargeted_Rename()
    {
        var attributes = new AttributeInfo
        {
            Renames = [new RenameSpec("Everywhere", []), new RenameSpec("ForVue", ["vue"]), new RenameSpec("ForAdmin", ["admin"])],
        };

        Assert.Equal("ForAdmin", FilterResolver.Resolve(attributes, "T", null, "admin", "vue").RenamedTo);
        Assert.Equal("ForVue", FilterResolver.Resolve(attributes, "T", null, "web", "vue").RenamedTo);
        Assert.Equal("Everywhere", FilterResolver.Resolve(attributes, "T", null, "mod", "dotnet").RenamedTo);
    }
}
