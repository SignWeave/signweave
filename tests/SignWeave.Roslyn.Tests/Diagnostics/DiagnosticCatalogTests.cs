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
    public void Every_Code_Is_Documented()
    {
        var docs = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md"));
        Assert.All(DiagnosticCatalog.All, d => Assert.Contains($"| `{d.Code}` |", docs));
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
