using System.Text.RegularExpressions;
using Xunit;

namespace SignWeave.Build.Tests;

/// <summary>
/// #299: every generator renders its templates with a context from <c>TemplateContexts.Create()</c>
/// (src/Shared/TemplateContexts.cs), which turns off Scriban's limits. A context made anywhere
/// else has the default <c>LimitToString</c> and cuts output longer than 1,048,576 characters
/// without an error. So does a template rendered with a model instead of a context, which makes
/// a context of its own.
/// </summary>
public sealed class TemplateContextGuardTests
{
    private const string Factory = "src/Shared/TemplateContexts.cs";

    [Fact]
    public void No_Code_Of_The_Generators_Creates_A_Template_Context_But_The_Factory()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal) || relative == Factory)
                continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                // A context constructed here, by its type or as a target-typed new(), or a template
                // rendered with a model of its own.
                if (Regex.IsMatch(lines[i], @"new\s+(Scriban\.)?TemplateContext\b|TemplateContext\s+\w+\s*=\s*new\s*\(|\.Render(Async)?\(\s*new\b|Template\.(Evaluate|ParseLiquid)\b"))
                    offenders.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(offenders.Count == 0, "Create the context with TemplateContexts.Create() (#299):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_Factory_Turns_Off_The_Limit_Of_A_String_And_Of_A_Loop()
    {
        var factory = File.ReadAllText(Path.Combine(RepoRoot(), Factory));

        Assert.Contains("LimitToString = 0", factory, StringComparison.Ordinal);
        Assert.Contains("LoopLimit = 0", factory, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root (SignWeave.slnx)");
    }
}
