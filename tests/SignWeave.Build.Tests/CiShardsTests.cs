using System.Text.RegularExpressions;
using Xunit;

namespace SignWeave.Build.Tests;

/// <summary>
/// ci.yml spreads the test projects over parallel jobs. A test project that is in no job
/// would never run on a pull request, and nothing else would say so.
/// </summary>
public sealed class CiShardsTests
{
    [Fact]
    public void Every_Test_Project_Is_In_Exactly_One_Shard_Of_The_Ci_Workflow()
    {
        var root = RepoRoot();
        var workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        var inShards = Regex.Matches(workflow, @"^\s+(tests/[A-Za-z0-9_.]+)\s*$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        var onDisk = Directory.EnumerateDirectories(Path.Combine(root, "tests"))
            .Where(dir => Directory.EnumerateFiles(dir, "*.Tests.csproj").Any())
            .Select(dir => "tests/" + Path.GetFileName(dir))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(onDisk);
        Assert.Equal(onDisk, inShards);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root (SignWeave.slnx)");
    }
}
