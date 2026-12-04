using System.Text.RegularExpressions;
using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Tests.Diagnostics;

/// <summary>ADR 0021: every diagnostic has a stable, unique, documented code.</summary>
public sealed class DiagnosticCatalogTests
{
    [Fact]
    public void Codes_Are_Unique_And_Well_Formed()
    {
        var codes = DiagnosticCatalog.All.Select(d => d.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(new Regex("^SW[1-59][0-9]{3}$"), c));
    }

    [Fact]
    public void Every_Descriptor_Is_In_The_List_Of_All()
    {
        // All is what the other checks read: a descriptor missing from it is neither checked for
        // a unique code nor for its documentation.
        var declared = typeof(DiagnosticCatalog)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(DiagnosticDescriptor))
            .Select(f => (DiagnosticDescriptor)f.GetValue(null)!)
            .ToList();

        Assert.Empty(declared.Except(DiagnosticCatalog.All).Select(d => d.Code));
        Assert.Equal(declared.Count, DiagnosticCatalog.All.Count);
    }

    [Fact]
    public void Every_Code_Is_Documented()
    {
        var docs = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md"));
        Assert.All(DiagnosticCatalog.All, d => Assert.Contains($"| `{d.Code}` |", docs));
    }

    [Fact]
    public void No_Diagnostic_Text_Names_A_Version()
    {
        // #264: a message and a row of the codes table say what is, not what a version will
        // change: "It will be removed in 1.0.0-beta.1" outlived that version. The list of
        // retired codes says when a code went, which is the past, and stays as it is.
        var version = new Regex(@"\b\d+\.\d+\.\d+\b");
        Assert.All(DiagnosticCatalog.All, d => Assert.DoesNotMatch(version, d.Title));

        var docs = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var codes = docs[..docs.IndexOf("### Retired codes", StringComparison.Ordinal)];
        Assert.All(codes.Split('\n').Where(line => line.StartsWith("| `SW", StringComparison.Ordinal)), row => Assert.DoesNotMatch(version, row));

        // The texts of the messages are written in the source: none promises a removal in a version.
        var promise = new Regex(@"removed in \d", RegexOptions.IgnoreCase);
        var sources = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Assert.All(sources, path => Assert.DoesNotMatch(promise, File.ReadAllText(path)));
    }

    [Theory]
    [InlineData(@"Found project reference without a matching metadata reference: C:\src\app\Lib\Lib.csproj", "Lib.csproj")]
    [InlineData("Msbuild failed when processing the file '/home/ci/app/Api/Api.csproj' with message: boom", "Api.csproj")]
    [InlineData("Something without a path", "workspace")]
    public void Project_Load_Diagnostics_Use_The_File_Name_As_A_Machine_Independent_Subject(string message, string subject)
    {
        var warning = WorkspaceDiagnostics.From(isFailure: false, message);
        Assert.Equal("SW9002", warning.Code);
        Assert.Equal(subject, warning.Subject);
        Assert.Equal(message, warning.Message);
        Assert.Equal("SW9001", WorkspaceDiagnostics.From(isFailure: true, message).Code);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root (SignWeave.slnx)");
    }
}
