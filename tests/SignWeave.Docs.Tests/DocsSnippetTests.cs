using System.Text.RegularExpressions;

namespace SignWeave.Docs.Tests;

/// <summary>
/// Keeps the code examples of the documentation equal to code that is compiled and run (#184).
/// <para>
/// A snippet is a fenced code block in a Markdown file with a reference in the line before it:
/// <c>&lt;!-- snippet: path/from/the/repository/root.ts#name --&gt;</c>. Its source is the region
/// of that file between a line that contains <c>docs:begin name</c> and one that contains
/// <c>docs:end name</c>, in whatever comment syntax the file has. The two must be equal, with
/// every run of whitespace counting as one space. Lines that mark another region are not part of
/// a region's text.
/// </para>
/// <para>
/// In the guides every code example has to be a snippet. In the reference, the README, the FAQ
/// and the page on use cases a block may instead be marked as an illustration, <c>&lt;!-- illustration: what it shows --&gt;</c>:
/// source that shows a pattern, or an excerpt of generated output, which no region can provide.
/// </para>
/// </summary>
public sealed partial class DocsSnippetTests
{
    /// <summary>The languages of a guide's code examples: each such block has to be a snippet.</summary>
    private static readonly HashSet<string> ExampleLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ts", "typescript", "tsx", "vue", "cs", "csharp", "razor",
    };

    private static readonly string Root = LocateRoot();

    [Fact]
    public void Every_Snippet_Equals_Its_Region()
    {
        var snippets = MarkdownFiles().SelectMany(Snippets).ToList();
        Assert.NotEmpty(snippets);

        var problems = new List<string>();
        foreach (var snippet in snippets)
        {
            var where = $"{Relative(snippet.File)}:{snippet.Line}";
            if (snippet.Source is null)
            {
                problems.Add($"{where}: a code block has to follow the snippet reference.");
                continue;
            }

            var source = Path.Combine(Root, snippet.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(source))
            {
                problems.Add($"{where}: the file {snippet.Path} does not exist.");
                continue;
            }

            if (Region(File.ReadAllLines(source), snippet.Name) is not { } region)
            {
                problems.Add($"{where}: {snippet.Path} has no region '{snippet.Name}' (docs:begin {snippet.Name} … docs:end {snippet.Name}).");
                continue;
            }

            if (Normalize(region) != Normalize(snippet.Source))
                problems.Add($"{where}: the snippet differs from the region '{snippet.Name}' of {snippet.Path}. The region is:\n{Dedent(region)}");
        }

        Assert.True(problems.Count == 0, string.Join("\n\n", problems));
    }

    [Fact]
    public void Every_Code_Example_Is_A_Snippet_Or_In_The_Reference_A_Marked_Illustration()
    {
        // The pages, and whether a block of theirs may be an illustration instead of a snippet.
        var pages = Directory.EnumerateFiles(Path.Combine(Root, "docs", "guides"), "*.md")
            .Append(Path.Combine(Root, "docs", "getting-started.md"))
            .Select(file => (File: file, Illustrations: false))
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, "docs", "reference"), "*.md")
                .Append(Path.Combine(Root, "README.md"))
                .Append(Path.Combine(Root, "docs", "faq.md"))
                .Append(Path.Combine(Root, "docs", "use-cases.md"))
                .Select(file => (File: file, Illustrations: true)))
            .ToList();

        var problems = new List<string>();
        foreach (var (file, illustrations) in pages)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (FenceStart().Match(lines[i]) is not { Success: true } fence)
                    continue;
                var marked = i > 0 && (Reference().IsMatch(lines[i - 1]) || (illustrations && Illustration().IsMatch(lines[i - 1])));
                if (ExampleLanguages.Contains(fence.Groups["language"].Value) && !marked)
                {
                    problems.Add($"{Relative(file)}:{i + 1}: a {fence.Groups["language"].Value} example without a snippet reference"
                        + (illustrations ? " or an illustration marker." : "."));
                }
                // On to the closing fence.
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(fence.Groups["fence"].Value, StringComparison.Ordinal); i++)
                {
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private sealed record Snippet(string File, int Line, string Path, string Name, string? Source);

    private static IEnumerable<Snippet> Snippets(string file)
    {
        var lines = File.ReadAllLines(file);
        for (var i = 0; i < lines.Length; i++)
        {
            if (Reference().Match(lines[i]) is not { Success: true } reference)
                continue;

            string? source = null;
            if (i + 1 < lines.Length && FenceStart().Match(lines[i + 1]) is { Success: true } fence)
            {
                var end = i + 2;
                while (end < lines.Length && !lines[end].TrimStart().StartsWith(fence.Groups["fence"].Value, StringComparison.Ordinal))
                    end++;
                source = string.Join("\n", lines[(i + 2)..end]);
            }
            yield return new Snippet(file, i + 1, reference.Groups["path"].Value, reference.Groups["name"].Value, source);
        }
    }

    /// <summary>The text of a region, or null when the file does not have it.</summary>
    private static string? Region(string[] lines, string name)
    {
        var begin = Array.FindIndex(lines, line => Marks(line, "docs:begin", name));
        var end = begin < 0 ? -1 : Array.FindIndex(lines, begin + 1, line => Marks(line, "docs:end", name));
        return end < 0
            ? null
            : string.Join("\n", lines[(begin + 1)..end].Where(line => !AnyMarker().IsMatch(line)));
    }

    private static bool Marks(string line, string marker, string name)
        => Regex.IsMatch(line, $@"{Regex.Escape(marker)} {Regex.Escape(name)}(?![\w-])");

    private static string Normalize(string text) => Whitespace().Replace(text, " ").Trim();

    private static string Dedent(string text)
    {
        var lines = text.Split('\n');
        var indent = lines.Where(line => line.Trim().Length > 0).Select(line => line.Length - line.TrimStart().Length).DefaultIfEmpty(0).Min();
        return string.Join("\n", lines.Select(line => line.Length >= indent ? line[indent..] : line.TrimStart()));
    }

    private static IEnumerable<string> MarkdownFiles()
    {
        // Not the folders of tools and builds, nor hidden ones: a worktree below the repository
        // is a second copy of every page.
        string[] skipped = ["node_modules", "bin", "obj", "tmp-output"];
        return Directory.EnumerateFiles(Root, "*.md", SearchOption.AllDirectories)
            .Where(path => !Relative(path).Split('/').Any(part => skipped.Contains(part) || (part.StartsWith('.') && part.Length > 1)));
    }

    private static string Relative(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

    private static string LocateRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"^\s*<!--\s*snippet:\s*(?<path>[^#\s]+)#(?<name>[\w-]+)\s*-->\s*$")]
    private static partial Regex Reference();

    [GeneratedRegex(@"^\s*<!--\s*illustration:\s*\S.*-->\s*$")]
    private static partial Regex Illustration();

    [GeneratedRegex(@"^\s*(?<fence>`{3,})\s*(?<language>[\w+-]*)")]
    private static partial Regex FenceStart();

    [GeneratedRegex(@"docs:(begin|end) [\w-]+")]
    private static partial Regex AnyMarker();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
