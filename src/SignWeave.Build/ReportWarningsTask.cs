using System.Text.Json;
using Microsoft.Build.Framework;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Build;

/// <summary>
/// The generator's warnings of the last run, kept next to the stamp: one JSON object per line
/// (#75). A build that skips the generation logs them again, so a warning is reported, and a
/// warning made an error fails, in every build until the backend changes.
/// </summary>
internal static class GeneratorWarnings
{
    // Info is absent from the lines of a version before it, which were all warnings (ADR 0039).
    private sealed record Entry(string Code, string File, string Text, bool Info = false);

    public static void Append(string path, string backendProject, IEnumerable<SignWeaveDiagnostic> diagnostics)
    {
        var lines = diagnostics.Select(d => JsonSerializer.Serialize(new Entry(d.Code, backendProject, d.Text, d.IsInfo))).ToList();
        if (lines.Count == 0)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.AppendAllText(path, string.Concat(lines.Select(l => l + "\n")));
    }

    public static IEnumerable<(string Code, string File, string Text, bool Info)> Read(string path)
    {
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.Length == 0)
                continue;
            var entry = JsonSerializer.Deserialize<Entry>(line);
            if (entry is not null)
                yield return (entry.Code, entry.File, entry.Text, entry.Info);
        }
    }
}

/// <summary>Logs the warnings <see cref="GenerateClientTask"/> kept in <see cref="WarningsFile"/>, with their codes (ADR 0021).</summary>
public sealed class ReportWarningsTask : Microsoft.Build.Utilities.Task
{
    [Required] public string WarningsFile { get; set; } = "";

    public override bool Execute()
    {
        if (!File.Exists(WarningsFile))
            return true;
        try
        {
            foreach (var (code, file, text, info) in GeneratorWarnings.Read(WarningsFile))
            {
                // An info is a message with its code, which never fails a build (ADR 0039).
                if (info)
                {
                    Log.LogMessage(
                        subcategory: "SignWeave", code: code, helpKeyword: null, file: file,
                        lineNumber: 0, columnNumber: 0, endLineNumber: 0, endColumnNumber: 0,
                        importance: MessageImportance.High, message: "{0}", text);
                    continue;
                }

                Log.LogWarning(
                    subcategory: "SignWeave", warningCode: code, helpKeyword: null, file: file,
                    lineNumber: 0, columnNumber: 0, endLineNumber: 0, endColumnNumber: 0,
                    message: "{0}", text);
            }
        }
        catch (JsonException ex)
        {
            Log.LogError("SignWeave: the saved warnings in '{0}' cannot be read ({1}). Build with --no-incremental.", WarningsFile, ex.Message);
        }
        return !Log.HasLoggedErrors;
    }
}
