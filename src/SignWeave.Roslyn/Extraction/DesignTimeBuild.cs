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

    /// <summary>
    /// True when the build ran and logged no error. False when it logged one, and also when the
    /// build could not be started: an unverified failure stays a failure.
    /// </summary>
    public static async Task<bool> IsCleanAsync(string projectPath, bool multiTargeted, CancellationToken cancellationToken)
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

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
                return false;

            // Read both streams while waiting, so a full pipe can't block the child.
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
            await Task.WhenAll(output, errors);
            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
