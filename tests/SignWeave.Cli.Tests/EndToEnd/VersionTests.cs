using System.Diagnostics;
using System.Reflection;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #407: <c>signweave --version</c> prints the version the generated files name in their first
/// line, and nothing else, in any directory.
/// </summary>
public sealed class VersionTests : IDisposable
{
    private readonly string _empty = Directory.CreateTempSubdirectory("signweave-version-").FullName;

    public void Dispose()
    {
        try
        { Directory.Delete(_empty, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task Version_Prints_The_Bare_Version_In_A_Directory_Without_A_Project()
    {
        var tool = Process.Start(new ProcessStartInfo("dotnet", $"\"{Path.Combine(AppContext.BaseDirectory, "signweave.dll")}\" --version")
        {
            WorkingDirectory = _empty,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        var errors = tool.StandardError.ReadToEndAsync();
        var output = await tool.StandardOutput.ReadToEndAsync();
        await tool.WaitForExitAsync();

        // What GenerateAgainstSampleBackendTests expects in the banner.
        var banner = typeof(GenerateCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        Assert.Equal(string.Empty, await errors);
        Assert.Equal(banner + Environment.NewLine, output);
        Assert.Equal(0, tool.ExitCode);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_empty));
    }

    [Fact]
    public void The_Help_Names_The_Option()
    {
        var help = new StringWriter();
        HelpText.WriteTo(help);

        Assert.Contains("signweave --version", help.ToString(), StringComparison.Ordinal);
    }
}
