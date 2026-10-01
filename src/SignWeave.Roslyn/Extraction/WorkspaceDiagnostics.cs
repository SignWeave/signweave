using System.Text.RegularExpressions;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Turns MSBuildWorkspace load messages into SW9001/SW9002. Their subject is the file name of the
/// project the message names (e.g. <c>Lib.csproj</c>), never its absolute path, so a warnings
/// baseline entry matches on every machine.
/// </summary>
internal static partial class WorkspaceDiagnostics
{
    public static SignWeaveDiagnostic From(bool isFailure, string message)
    {
        var project = ProjectFileName().Match(message);
        return new SignWeaveDiagnostic(
            isFailure ? DiagnosticCatalog.ProjectLoadFailure : DiagnosticCatalog.ProjectLoadWarning,
            project.Success ? project.Value : "workspace",
            message);
    }

    [GeneratedRegex(@"[^\\/'""\s]+\.(?:cs|vb|fs)proj\b")]
    private static partial Regex ProjectFileName();
}
