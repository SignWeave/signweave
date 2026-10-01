using System.Text;
using System.Text.Json;

namespace SignWeave.Output;

/// <summary>What one <see cref="GeneratedOutput.Write"/> did, as full paths.</summary>
internal sealed record OutputResult(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Deleted,
    IReadOnlyList<(string Path, string Error)> NotDeleted);

/// <summary>
/// Writes generated files into an output folder and keeps it free of stale ones (#125, ADR 0024):
/// every run records the files it generated in <see cref="ManifestFileName"/>, and the next run
/// deletes the files the previous manifest lists but that are no longer generated, plus the
/// directories that deletion leaves empty. Files the manifest doesn't list are never touched, so a
/// first run without a manifest deletes nothing. Shared by the CLI and the MSBuild task.
/// </summary>
internal static class GeneratedOutput
{
    public const string ManifestFileName = ".signweave-manifest.json";

    private const string ManifestComment =
        "Written by SignWeave. A later run deletes the listed files it no longer generates; other files are never touched.";

    /// <param name="outDir">The output folder; created if missing.</param>
    /// <param name="files">The generated files, with paths relative to <paramref name="outDir"/> (forward slashes).</param>
    /// <param name="skipUnchanged">Leave files whose contents are already identical untouched (MSBuild incrementality).</param>
    public static OutputResult Write(string outDir, IReadOnlyList<(string RelativePath, string Contents)> files, bool skipUnchanged)
    {
        var root = Path.GetFullPath(outDir);
        Directory.CreateDirectory(root);
        var manifestPath = Path.Combine(root, ManifestFileName);

        var current = files.Select(f => Normalize(f.RelativePath)).ToHashSet(StringComparer.Ordinal);

        // Delete before writing: on a case-insensitive file system, a case-only rename then
        // deletes the old name and writes the new one, instead of deleting the fresh file.
        var deleted = new List<string>();
        var notDeleted = new List<(string Path, string Error)>();
        var kept = new List<string>();
        foreach (var stale in ReadManifest(manifestPath).Where(p => !current.Contains(p)))
        {
            if (Resolve(root, stale) is not { } path)
                continue;
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    deleted.Add(path);
                    PruneEmptyDirectories(root, Path.GetDirectoryName(path)!);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notDeleted.Add((path, ex.Message));
                kept.Add(stale); // stays listed, so the next run tries again
            }
        }

        var written = new List<string>();
        foreach (var (relativePath, contents) in files)
        {
            var path = Path.Combine(root, relativePath);
            if (WriteIfNeeded(path, contents, skipUnchanged))
                written.Add(path);
        }

        WriteIfNeeded(manifestPath, FormatManifest(current.Concat(kept)), skipUnchanged);
        return new OutputResult(written, deleted, notDeleted);
    }

    private static bool WriteIfNeeded(string path, string contents, bool skipUnchanged)
    {
        if (skipUnchanged && File.Exists(path) && File.ReadAllText(path) == contents)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return true;
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/');

    /// <summary>The full path of a manifest entry, or null when it would leave the output folder.</summary>
    private static string? Resolve(string root, string entry)
    {
        if (entry.Length == 0 || Path.IsPathRooted(entry))
            return null;
        var path = Path.GetFullPath(Path.Combine(root, entry));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static void PruneEmptyDirectories(string root, string directory)
    {
        while (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase)
               && Directory.Exists(directory)
               && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
            directory = Path.GetDirectoryName(directory)!;
        }
    }

    /// <summary>The previous run's entries; none when there is no manifest or it can't be read.</summary>
    private static IReadOnlyList<string> ReadManifest(string path)
    {
        if (!File.Exists(path))
            return [];
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("files", out var entries) && entries.ValueKind == JsonValueKind.Array
                ? entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => Normalize(e.GetString()!)).ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string FormatManifest(IEnumerable<string> entries)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteString("comment", ManifestComment);
            writer.WriteStartArray("files");
            foreach (var entry in entries.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                writer.WriteStringValue(entry);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
