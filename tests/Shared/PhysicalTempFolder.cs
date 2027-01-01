using System.Runtime.CompilerServices;

namespace SignWeave.Tests.Shared;

/// <summary>
/// Lets the tests and the commands they start use the temp folder by its physical path. On macOS
/// it is below <c>/var</c>, a link to <c>/private/var</c>. In a folder reached through a link,
/// <c>dotnet restore</c> leaves the referenced projects out of the assets file there, and the
/// build then lacks every project that is referenced by way of another one.
/// </summary>
internal static class PhysicalTempFolder
{
    [ModuleInitializer]
    internal static void Use()
    {
        if (!OperatingSystem.IsWindows())
            Environment.SetEnvironmentVariable("TMPDIR", Physical(Path.GetTempPath()));
    }

    private static string Physical(string folder)
    {
        var path = Path.GetPathRoot(folder)!;
        foreach (var name in folder[path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, name);
            path = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        return path;
    }
}
