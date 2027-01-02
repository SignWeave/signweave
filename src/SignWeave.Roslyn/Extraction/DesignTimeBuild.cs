using System.ComponentModel;
using System.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Runs a project's design-time build once more, to learn what MSBuildWorkspace does not pass on:
/// whether MSBuild logged an error or only warnings (#150). MSBuildWorkspace builds out of process
/// and takes no logger, and its failure message has no severity or code.
/// </summary>
internal static class DesignTimeBuild
{
    // The global properties MSBuildWorkspace's build host sets (Roslyn's ProjectBuildManager), so
    // this build logs what that one logged.
    private const string Properties =
        "-p:DesignTimeBuild=true;BuildingInsideVisualStudio=true;BuildProjectReferences=false;BuildingProject=false;"
        + "ProvideCommandLineArgs=true;SkipCompilerExecution=true;ContinueOnError=ErrorAndContinue;"
        + "ShouldUnsetParentConfigurationAndPlatform=false";

    // What MSBuildLocator sets in this process when it registers an SDK, for the MSBuild assemblies
    // loaded here. A child process inherits them.
    private static readonly string[] LocatorVariables = ["MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath"];

    /// <summary>
    /// Takes the variables of the SDK this process registered out of a child's environment. The
    /// child is <c>dotnet msbuild</c>, and the SDK it runs is the one <c>dotnet</c> resolves in the
    /// project's directory, which can be a newer one: MSBuildLocator only registers an SDK up to
    /// the major version of the runtime the tool runs on. With one SDK's MSBuild and another one's
    /// paths the build can fail without logging an error (#169).
    /// </summary>
    internal static void RemoveLocatorVariables(IDictionary<string, string?> environment)
    {
        foreach (var name in LocatorVariables)
        {
            // Environment variable names are case-insensitive on Windows only; the dictionary of a
            // ProcessStartInfo follows the platform.
            foreach (var key in environment.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
                environment.Remove(key);
        }
    }

    /// <summary>
    /// True when the build ran and logged no error. False when it logged one, and also when the
    /// build could not be started or did not end within <paramref name="limit"/> (#453): an
    /// unverified failure stays a failure.
    /// </summary>
    public static async Task<bool> IsCleanAsync(string projectPath, bool multiTargeted, TimeSpan limit, CancellationToken cancellationToken)
        => await RunAsync(CreateStartInfo(projectPath, multiTargeted), limit, cancellationToken) == 0;

    /// <summary>The exit code; null for a process that could not be started or was stopped at the limit.</summary>
    internal static async Task<int?> RunAsync(ProcessStartInfo startInfo, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        end.CancelAfter(limit);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
                return null;

            // Read both streams while waiting, so a full pipe can't block the child.
            var output = process.StandardOutput.ReadToEndAsync(end.Token);
            var errors = process.StandardError.ReadToEndAsync(end.Token);
            try
            {
                await process.WaitForExitAsync(end.Token);
                await Task.WhenAll(output, errors);
            }
            catch (OperationCanceledException) when (process.HasExited && !cancellationToken.IsCancellationRequested)
            {
                // A process the build left behind still holds the pipes. The build itself has ended.
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    /// <summary>The <c>dotnet msbuild</c> call of the re-build, with the environment its process gets.</summary>
    internal static ProcessStartInfo CreateStartInfo(string projectPath, bool multiTargeted)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var startInfo = new ProcessStartInfo(string.IsNullOrEmpty(host) ? "dotnet" : host)
        {
            // The project's directory, so its global.json selects the SDK.
            WorkingDirectory = Path.GetDirectoryName(projectPath) ?? string.Empty,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // A multi-targeted project compiles in its inner builds, one per target framework.
        string[] targets = multiTargeted ? ["-target:DispatchToInnerBuilds", "-p:InnerTargets=Compile"] : ["-target:Compile"];
        string[] arguments =
        [
            "msbuild", projectPath, "-nologo", "-verbosity:quiet", "-nodeReuse:false",
            // A response file could add switches (-warnaserror) that MSBuildWorkspace's build does not have.
            "-noAutoResponse",
            Properties,
            .. targets,
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        RemoveLocatorVariables(startInfo.Environment);
        return startInfo;
    }
}
