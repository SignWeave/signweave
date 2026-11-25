using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>
/// #127: the versions of the packages the generated .NET project references are set with the
/// <c>dotnet</c> target's <c>packageVersions</c> map, or left to the consuming repository's
/// central package management with <c>centralPackageManagement: true</c> (ADR 0005, addendum).
/// </summary>
public sealed class PackageVersionOptionsTests
{
    [Fact]
    public void PackageVersions_Is_A_Map_Of_Package_And_Version_Under_The_Package_Id_NuGet_Knows()
    {
        const string yaml = """
            targets:
              - name: dotnet
                options:
                  packageVersions:
                    Microsoft.AspNetCore.SignalR.Client: 8.0.11
                    system.text.json: "[8.0.5]"
            """;

        var options = DotNetTargetOptions.From(ConfigLoader.Parse(yaml).FindTarget("dotnet"));

        Assert.Equal(
            ["Microsoft.AspNetCore.SignalR.Client=8.0.11", "System.Text.Json=[8.0.5]"],
            options.PackageVersions.Select(p => $"{p.Key}={p.Value}").Order(StringComparer.Ordinal));
        Assert.False(options.CentralPackageManagement);
    }

    [Fact]
    public void Without_The_Options_Nothing_Is_Set()
    {
        var options = DotNetTargetOptions.From(ConfigLoader.Parse("targets:\n  - name: dotnet\n").FindTarget("dotnet"));

        Assert.Empty(options.PackageVersions);
        Assert.False(options.CentralPackageManagement);
    }

    [Fact]
    public void A_Package_The_Project_Does_Not_Reference_Is_Refused_With_The_Ones_It_Does()
    {
        const string yaml = "targets:\n  - name: dotnet\n    options:\n      packageVersions:\n        Newtonsoft.Json: 13.0.3\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));

        Assert.Contains("'Newtonsoft.Json'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Extensions.Options", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"8.0 .1\"")]
    [InlineData("\"8.0.1\\\" Foo=\\\"x\"")]
    [InlineData("latest")]
    public void A_Value_That_Is_No_Version_Is_Refused(string value)
    {
        var yaml = $"targets:\n  - name: dotnet\n    options:\n      packageVersions:\n        System.Text.Json: {value}\n";

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));

        Assert.Contains("packageVersions", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8.0.11")]
    [InlineData("8.0.*")]
    [InlineData("\"[8.0.11]\"")]
    [InlineData("\"[8.0.1,9.0)\"")]
    [InlineData("\"[8.0.1, 9.0)\"")]
    [InlineData("9.0.0-preview.1")]
    public void A_Version_A_Range_Or_A_Floating_Version_Is_Taken(string value)
    {
        var yaml = $"targets:\n  - name: dotnet\n    options:\n      packageVersions:\n        System.Text.Json: {value}\n";

        Assert.Single(DotNetTargetOptions.From(ConfigLoader.Parse(yaml).FindTarget("dotnet")).PackageVersions);
    }

    [Fact]
    public void PackageVersions_Must_Be_A_Map()
    {
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: dotnet\n    options:\n      packageVersions: 8.0.11\n"));

        Assert.Contains("packageVersions", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CentralPackageManagement_Is_True_Or_False()
    {
        Assert.True(DotNetTargetOptions.From(ConfigLoader.Parse("targets:\n  - name: dotnet\n    options:\n      centralPackageManagement: true\n").FindTarget("dotnet")).CentralPackageManagement);
        Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: dotnet\n    options:\n      centralPackageManagement: yes\n"));
    }

    [Fact]
    public void Both_Together_Are_Refused_Since_The_Central_Versions_Win()
    {
        const string yaml = """
            targets:
              - name: dotnet
                options:
                  centralPackageManagement: true
                  packageVersions:
                    System.Text.Json: 8.0.5
            """;

        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));

        Assert.Contains("Directory.Packages.props", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Other_Adapters_Do_Not_Take_The_Options()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.Parse("targets:\n  - name: vue\n    options:\n      centralPackageManagement: true\n"));
    }
}
