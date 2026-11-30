using System.Text.RegularExpressions;

namespace SignWeave.Docs.Tests;

/// <summary>
/// What keeps the <c>docs/</c> folder whole (#264): it is also shipped on its own, so a link may
/// not leave it; a link into the source repository names a file that exists; the decision
/// records have numbers of their own; and the glossary page says what the project's glossary says.
/// </summary>
public sealed partial class DocsStructureTests
{
    private const string Repository = "https://github.com/SignWeave/signweave/";

    private static readonly string Root = LocateRoot();

    private static readonly string Docs = Path.Combine(Root, "docs");

    /// <summary>Every Markdown file under <c>docs/</c>, with its links' targets.</summary>
    private static IEnumerable<(string File, string Target)> Links()
        => Directory.EnumerateFiles(Docs, "*.md", SearchOption.AllDirectories)
            .SelectMany(file => Targets(File.ReadAllText(file)).Select(target => (file, target)));

    /// <summary>
    /// The targets of the links of a Markdown text: inline links, also in angle brackets
    /// (<c>[t](&lt;a b.md&gt;)</c>), reference definitions and HTML anchors.
    /// </summary>
    private static IEnumerable<string> Targets(string markdown)
        => LinkTarget().Matches(markdown).Select(m => m.Groups["target"].Value);

    [Theory]
    [InlineData("[t](../a.md)", "../a.md")]
    [InlineData("[t](../a.md \"title\")", "../a.md")]
    [InlineData("[t](<../a b.md>)", "../a b.md")]
    [InlineData("[t]: ../a.md", "../a.md")]
    [InlineData("<a href=\"../a.md\">t</a>", "../a.md")]
    [InlineData("<a id=\"x\" href='../a.md'>t</a>", "../a.md")]
    public void Every_Form_Of_A_Link_Is_Read(string markdown, string target)
        => Assert.Equal([target], Targets(markdown));

    [Fact]
    public void No_Relative_Link_Leaves_The_Docs_Folder()
    {
        var leaving = Links()
            .Where(link => !Scheme().IsMatch(link.Target) && !link.Target.StartsWith('#'))
            .Where(link =>
            {
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(link.File)!, link.Target.Split('#')[0]));
                return !path.StartsWith(Docs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            })
            .Select(link => $"{Path.GetRelativePath(Root, link.File)}: {link.Target}")
            .ToList();

        // A file outside docs/ is linked with its repository URL, Repository + "blob/main/…".
        Assert.True(leaving.Count == 0, "Links that leave docs/:\n" + string.Join("\n", leaving));
    }

    [Fact]
    public void A_Link_Into_The_Repository_Names_A_File_That_Exists()
    {
        var missing = Links()
            .Where(link => link.Target.StartsWith(Repository, StringComparison.Ordinal))
            .Select(link => (link.File, Match: RepositoryPath().Match(link.Target[Repository.Length..])))
            .Where(link => !link.Match.Success
                || !(link.Match.Groups["kind"].Value == "blob"
                    ? File.Exists(Path.Combine(Root, link.Match.Groups["path"].Value))
                    : Directory.Exists(Path.Combine(Root, link.Match.Groups["path"].Value))))
            .Select(link => $"{Path.GetRelativePath(Root, link.File)}: {link.Match.Value}")
            .ToList();

        Assert.True(missing.Count == 0, "Repository links without their file:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_Decision_Record_Has_A_Number_Of_Its_Own()
    {
        // The one pair that shares a number keeps it, so that links stay valid (docs/adr/README.md).
        string[] sharedNumbers = ["0001"];

        var taken = Directory.EnumerateFiles(Path.Combine(Docs, "adr"), "*.md")
            .Select(Path.GetFileName)
            .Where(name => AdrNumber().IsMatch(name!))
            .GroupBy(name => name![..4])
            .Where(group => group.Count() > 1 && !sharedNumbers.Contains(group.Key))
            .Select(group => string.Join(", ", group))
            .ToList();

        Assert.True(taken.Count == 0, "Decision records that share a number:\n" + string.Join("\n", taken));
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(Docs, "adr"), "0001-*.md").Count());
    }

    [Fact]
    public void The_Glossary_Page_Defines_Each_Term_As_The_Project_Glossary_Does()
    {
        var project = Definitions(File.ReadAllText(Path.Combine(Root, "CONTEXT.md")));
        var page = Definitions(File.ReadAllText(Path.Combine(Docs, "glossary.md")));

        Assert.NotEmpty(page);
        Assert.All(page, term => Assert.Equal(project.GetValueOrDefault(term.Key), term.Value));
    }

    /// <summary>The terms of a glossary in the form <c>**Term**:</c> and the line after it.</summary>
    private static Dictionary<string, string> Definitions(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var terms = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            if (Term().Match(lines[i]) is { Success: true } term)
                terms[term.Groups["term"].Value] = lines[i + 1];
        }
        return terms;
    }

    private static string LocateRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    // An inline link, [text](target) or [text](<target>), a reference definition, [label]: target,
    // and an HTML anchor, <a href="target">.
    [GeneratedRegex(@"\]\(<(?<target>[^>]+)>(\s+""[^""]*"")?\)|\]\((?<target>[^)\s<][^)\s]*)(\s+""[^""]*"")?\)|^\s*\[[^\]]+\]:\s*(?<target>\S+)|<a\s[^>]*?href\s*=\s*[""'](?<target>[^""']+)[""']", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex LinkTarget();

    [GeneratedRegex(@"^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    [GeneratedRegex(@"^(?<kind>blob|tree)/main/(?<path>[^#?]+)")]
    private static partial Regex RepositoryPath();

    [GeneratedRegex(@"^\d{4}-.+\.md$")]
    private static partial Regex AdrNumber();

    [GeneratedRegex(@"^\*\*(?<term>[^*]+)\*\*:$")]
    private static partial Regex Term();
}
