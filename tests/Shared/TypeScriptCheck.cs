using System.Diagnostics;

// Xunit's types are written out: some of the projects this file is linked into have the
// namespace as a global using, where a using directive here would be flagged as unnecessary.
namespace SignWeave.Tests.Shared;

/// <summary>
/// Type-checks generated TypeScript with <c>tsc --noEmit</c> (#51), the counterpart to compiling
/// generated C#. The compiler and the packages a generated client imports come from the npm
/// project in <c>tests/TypeScriptCheck</c>, which <c>npm ci</c> installs.
/// </summary>
internal static class TypeScriptCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private static readonly string Project = LocateProject();

    private static string Compiler => Path.Combine(Project, "node_modules", "typescript", "bin", "tsc");

    /// <summary>
    /// Why a test that needs the compiler is skipped, or null when it runs. Without the
    /// installed packages a developer's run skips. A CI run never does: the tests would stop
    /// checking anything without anyone noticing, so there they run and fail.
    /// </summary>
    public static string? SkipReason
        => File.Exists(Compiler) || Environment.GetEnvironmentVariable("CI") is "true" or "1"
            ? null
            : "The TypeScript compiler is not installed; run `npm ci` in tests/TypeScriptCheck.";

    /// <summary>Fails with the compiler's output unless the files type-check together.</summary>
    public static void AssertTypeChecks(IEnumerable<(string RelativePath, string Contents)> files)
    {
        Xunit.Assert.True(File.Exists(Compiler), $"{Compiler} is missing; run `npm ci` in tests/TypeScriptCheck.");

        // Below the npm project, so imports of "vue", "react" and "@microsoft/signalr" resolve
        // to its node_modules.
        var work = Path.Combine(Project, ".work", Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (relativePath, contents) in files)
            {
                var path = Path.Combine(work, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, contents);
            }
            File.WriteAllText(
                Path.Combine(work, "tsconfig.json"),
                """{ "extends": "../../tsconfig.base.json", "include": ["**/*.ts"] }""");

            var (exitCode, output) = Run(work);
            Xunit.Assert.True(exitCode == 0, $"tsc reported errors (exit code {exitCode}):\n{output}");
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best effort; a failure to clean up must not replace the test's own result.
            }
        }
    }

    private static (int ExitCode, string Output) Run(string work)
    {
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Compiler);
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(work);
        start.ArgumentList.Add("--pretty");
        start.ArgumentList.Add("false");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start node.");
        // tsc writes its diagnostics to stdout. Both streams are read while it runs, so a full
        // pipe cannot block it.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            Xunit.Assert.Fail($"tsc did not finish within {Timeout.TotalMinutes} minutes.");
        }

        return (process.ExitCode, (stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult()).Trim());
    }

    private static string LocateProject()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "TypeScriptCheck");
            if (File.Exists(Path.Combine(candidate, "package.json")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate tests/TypeScriptCheck from " + AppContext.BaseDirectory);
    }
}

/// <summary>A fact that type-checks generated TypeScript; see <see cref="TypeScriptCheck.SkipReason"/>.</summary>
internal sealed class TypeScriptFactAttribute : Xunit.FactAttribute
{
    public TypeScriptFactAttribute() => Skip = TypeScriptCheck.SkipReason;
}

/// <summary>A theory that type-checks generated TypeScript; see <see cref="TypeScriptCheck.SkipReason"/>.</summary>
internal sealed class TypeScriptTheoryAttribute : Xunit.TheoryAttribute
{
    public TypeScriptTheoryAttribute() => Skip = TypeScriptCheck.SkipReason;
}
