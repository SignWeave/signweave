using Xunit;

namespace SignWeave.Config.Tests;

public sealed class FilterResolverTests
{
    [Fact]
    public void Default_When_No_Attributes_And_No_Config_Is_Included()
    {
        var decision = FilterResolver.Resolve(
            attributes: null,
            fullTypeName: "MyApp.Foo",
            target: null,
            targetName: "typescript");

        Assert.True(decision.IsIncluded);
        Assert.Equal("Default", decision.Reason);
        Assert.Null(decision.RenamedTo);
    }

    [Fact]
    public void Attribute_Exclude_With_Empty_Targets_Applies_To_All_Targets()
    {
        var attr = new AttributeInfo { HasExclude = true };

        var decision = FilterResolver.Resolve(attr, "MyApp.Foo", null, "typescript");

        Assert.False(decision.IsIncluded);
        Assert.Equal("Attribute:ClientExclude", decision.Reason);
    }

    [Fact]
    public void Attribute_Exclude_With_Target_List_Only_Applies_To_Listed_Targets()
    {
        var attr = new AttributeInfo
        {
            HasExclude = true,
            ExcludeTargets = ["typescript"],
        };

        var forTs = FilterResolver.Resolve(attr, "MyApp.Foo", null, "typescript");
        Assert.False(forTs.IsIncluded);

        var forNet = FilterResolver.Resolve(attr, "MyApp.Foo", null, "dotnet");
        Assert.True(forNet.IsIncluded);
        Assert.Equal("Default", forNet.Reason);
    }

    [Fact]
    public void Attribute_Include_Overrides_Config_Exclude()
    {
        var attr = new AttributeInfo { HasInclude = true };
        var config = new TargetConfig
        {
            Name = "typescript",
            Exclude = ["MyApp.**"],
        };

        var decision = FilterResolver.Resolve(attr, "MyApp.Foo", config, "typescript");

        Assert.True(decision.IsIncluded);
        Assert.Equal("Attribute:ClientInclude", decision.Reason);
    }

    [Fact]
    public void Attribute_Exclude_Wins_Over_Attribute_Include()
    {
        var attr = new AttributeInfo
        {
            HasInclude = true,
            HasExclude = true,
        };

        var decision = FilterResolver.Resolve(attr, "MyApp.Foo", null, "typescript");

        Assert.False(decision.IsIncluded);
        Assert.Equal("Attribute:ClientExclude", decision.Reason);
    }

    [Fact]
    public void Config_Exclude_Glob_Blocks_Matching_Name()
    {
        var config = new TargetConfig
        {
            Name = "typescript",
            Exclude = ["MyApp.Internal.**"],
        };

        var inside = FilterResolver.Resolve(null, "MyApp.Internal.Foo", config, "typescript");
        Assert.False(inside.IsIncluded);
        Assert.Equal("Config:Exclude", inside.Reason);

        var outside = FilterResolver.Resolve(null, "MyApp.Contracts.Foo", config, "typescript");
        Assert.True(outside.IsIncluded);
        Assert.Equal("Default", outside.Reason);
    }

    [Fact]
    public void Config_Include_Set_Excludes_Non_Matching_Names()
    {
        var config = new TargetConfig
        {
            Name = "typescript",
            Include = ["MyApp.Contracts.**"],
        };

        var inside = FilterResolver.Resolve(null, "MyApp.Contracts.Foo", config, "typescript");
        Assert.True(inside.IsIncluded);
        Assert.Equal("Config:Include", inside.Reason);

        var outside = FilterResolver.Resolve(null, "MyApp.Other.Foo", config, "typescript");
        Assert.False(outside.IsIncluded);
        Assert.Equal("Config:NotInIncludeSet", outside.Reason);
    }

    [Fact]
    public void An_Include_Entry_That_Names_The_Type_Is_Told_Apart_From_A_Glob_That_Covers_It()
    {
        // #176: a glob is a gate the type passes; an entry without a wildcard that is the type's
        // full name is an explicit include, also when a glob covers the type as well.
        var config = new TargetConfig
        {
            Name = "typescript",
            Include = ["MyApp.Contracts.**", "MyApp.Contracts.Foo", "MyApp.Other.*"],
        };

        Assert.Equal("Config:IncludeByName", FilterResolver.Resolve(null, "MyApp.Contracts.Foo", config, "typescript").Reason);
        Assert.Equal("Config:Include", FilterResolver.Resolve(null, "MyApp.Contracts.Bar", config, "typescript").Reason);
        Assert.Equal("Config:Include", FilterResolver.Resolve(null, "MyApp.Other.Foo", config, "typescript").Reason);
        Assert.True(FilterResolver.Resolve(null, "MyApp.Contracts.Foo", config, "typescript").IsIncluded);
    }

    [Fact]
    public void Config_Exclude_Wins_Over_Config_Include()
    {
        var config = new TargetConfig
        {
            Name = "typescript",
            Include = ["MyApp.**"],
            Exclude = ["MyApp.Internal.**"],
        };

        var included = FilterResolver.Resolve(null, "MyApp.Contracts.Foo", config, "typescript");
        Assert.True(included.IsIncluded);

        var excluded = FilterResolver.Resolve(null, "MyApp.Internal.Foo", config, "typescript");
        Assert.False(excluded.IsIncluded);
        Assert.Equal("Config:Exclude", excluded.Reason);
    }

    [Fact]
    public void Rename_Target_Specific_Wins_Over_Untargeted()
    {
        var attr = new AttributeInfo
        {
            Renames =
            [
                new RenameSpec("UnspecifiedName", []),
                new RenameSpec("SpecificName", ["typescript"]),
            ],
        };

        var ts = FilterResolver.Resolve(attr, "MyApp.Foo", null, "typescript");
        Assert.Equal("SpecificName", ts.RenamedTo);

        var net = FilterResolver.Resolve(attr, "MyApp.Foo", null, "dotnet");
        Assert.Equal("UnspecifiedName", net.RenamedTo);
    }

    [Fact]
    public void Rename_Only_Untargeted_Applies_To_All_Targets()
    {
        var attr = new AttributeInfo
        {
            Renames = [new RenameSpec("GenericName", [])],
        };

        var ts = FilterResolver.Resolve(attr, "MyApp.Foo", null, "typescript");
        Assert.Equal("GenericName", ts.RenamedTo);

        var net = FilterResolver.Resolve(attr, "MyApp.Foo", null, "dotnet");
        Assert.Equal("GenericName", net.RenamedTo);
    }
}
