using SignWeave.Cli.Cli;
using Xunit;

namespace SignWeave.Cli.Tests;

public sealed class CliParserTests
{
    [Fact]
    public void Empty_Args_Triggers_Help()
    {
        var parsed = CliParser.Parse([]);

        Assert.True(parsed.Options.Help);
        Assert.Empty(parsed.Errors);
    }

    [Fact]
    public void Help_Flag_Sets_Help_True()
    {
        var parsed = CliParser.Parse(["-h"]);

        Assert.True(parsed.Options.Help);
    }

    [Fact]
    public void Long_Help_Flag_Sets_Help_True()
    {
        var parsed = CliParser.Parse(["--help"]);

        Assert.True(parsed.Options.Help);
    }

    [Fact]
    public void Unknown_Command_Produces_Error()
    {
        var parsed = CliParser.Parse(["compile"]);

        Assert.NotEmpty(parsed.Errors);
        Assert.Contains(parsed.Errors, e => e.Contains("unknown command"));
    }

    [Fact]
    public void Generate_Without_Project_Reports_Required_Error()
    {
        var parsed = CliParser.Parse(["generate"]);

        Assert.Contains(parsed.Errors, e => e.Contains("--project is required"));
    }

    [Fact]
    public void Generate_With_All_Options_Parses_Cleanly()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--target", "typescript", "--out", "./out"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal("Api.csproj", parsed.Options.Project);
        Assert.Equal("typescript", parsed.Options.Target);
        Assert.Equal("./out", parsed.Options.Out);
    }

    [Fact]
    public void Generate_Leaves_Target_And_Out_Unset_For_The_Command_To_Resolve()
    {
        // ADR 0022: without --target a config generates every consumer, and a consumer's output
        // is the default for --out; the command applies "typescript" and "./generated" otherwise.
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj"]);

        Assert.Null(parsed.Options.Target);
        Assert.Null(parsed.Options.Out);
    }

    [Fact]
    public void Unknown_Argument_After_Generate_Produces_Error()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--bogus", "value"]);

        Assert.Contains(parsed.Errors, e => e.Contains("unknown argument") && e.Contains("--bogus"));
    }

    [Fact]
    public void Project_Flag_Without_Value_Produces_Error()
    {
        var parsed = CliParser.Parse(["generate", "--project"]);

        Assert.Contains(parsed.Errors, e => e.Contains("--project requires a value"));
    }

    [Fact]
    public void Generate_With_Config_Flag_Parses_Cleanly()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--config", "signweave.yaml"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal("signweave.yaml", parsed.Options.Config);
    }

    [Fact]
    public void Generate_Without_Config_Flag_Has_Null_Config()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj"]);

        Assert.Null(parsed.Options.Config);
    }

    [Fact]
    public void Config_Flag_Without_Value_Produces_Error()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--config"]);

        Assert.Contains(parsed.Errors, e => e.Contains("--config requires a value"));
    }

    [Fact]
    public void Generate_With_Target_Vue_Parses_Cleanly()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--target", "vue"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal("vue", parsed.Options.Target);
    }

    [Fact]
    public void Generate_With_Target_React_Parses_Cleanly()
    {
        var parsed = CliParser.Parse(["generate", "--project", "Api.csproj", "--target", "react"]);

        Assert.Empty(parsed.Errors);
        Assert.Equal("react", parsed.Options.Target);
    }

    [Fact]
    public void Warning_Flags_Are_Parsed()
    {
        var parsed = CliParser.Parse(["generate", "--project", "a.csproj", "--warnings-as-errors", "--warnings-baseline", "b.txt", "--update-warnings-baseline"]);

        Assert.Empty(parsed.Errors);
        Assert.True(parsed.Options.WarningsAsErrors);
        Assert.Equal("b.txt", parsed.Options.WarningsBaseline);
        Assert.True(parsed.Options.UpdateWarningsBaseline);
    }

    [Fact]
    public void Check_Flag_Is_Parsed()
    {
        var parsed = CliParser.Parse(["generate", "--project", "a.csproj", "--check", "--warnings-baseline", "b.txt"]);

        Assert.Empty(parsed.Errors);
        Assert.True(parsed.Options.Check);
    }

    [Fact]
    public void Check_Is_Off_By_Default()
    {
        var parsed = CliParser.Parse(["generate", "--project", "a.csproj"]);

        Assert.False(parsed.Options.Check);
    }

    [Fact]
    public void Check_Refuses_To_Update_The_Warnings_Baseline()
    {
        // #198: a check must not write.
        var parsed = CliParser.Parse(["generate", "--project", "a.csproj", "--check", "--warnings-baseline", "b.txt", "--update-warnings-baseline"]);

        Assert.Contains(parsed.Errors, e => e.Contains("--check cannot be combined with --update-warnings-baseline", StringComparison.Ordinal));
    }

    [Fact]
    public void Updating_A_Baseline_Needs_Its_Path()
    {
        var parsed = CliParser.Parse(["generate", "--project", "a.csproj", "--update-warnings-baseline"]);

        Assert.Contains(parsed.Errors, e => e.Contains("--warnings-baseline", StringComparison.Ordinal));
    }
}
