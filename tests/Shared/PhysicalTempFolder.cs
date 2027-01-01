using System.Runtime.CompilerServices;

namespace SignWeave.Tests.Shared;

/// <summary>
/// Lets the tests and the commands they start use the temp folder by its physical path. On macOS
/// it is below <c>/var</c>, a link to <c>/private/var</c>. In a folder reached through a link,
/// <c>dotnet restore</c> leaves the referenced projects out of the assets file there, and the
/// build then lacks every project that is referenced by way of another one. A relative path that
/// leads out of the temp folder would be wrong as well: <c>..</c> is resolved in the physical folder.
/// </summary>
internal static class PhysicalTempFolder
{
    [ModuleInitializer]
    internal static void Use()
    {
        var temp = Path.GetTempPath();
        if (!OperatingSystem.IsWindows() && Directory.Exists(temp))
            Environment.SetEnvironmentVariable("TMPDIR", Physical(temp));
    }

    internal static string Physical(string folder)
    {
        var path = Path.GetPathRoot(folder)!;
        foreach (var name in folder[path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, name);
            // The target can be reached through links itself.
            if (new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: false) is { } target)
                path = Physical(target.FullName);
        }
        return path;
    }
}
