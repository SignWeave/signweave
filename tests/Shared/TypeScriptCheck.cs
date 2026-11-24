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
        => InWorkFolder(files, """{ "extends": "../../tsconfig.base.json", "include": ["**/*.ts"] }""", Compile);

    /// <summary>
    /// The same with compiler options that differ from the base, as a JSON object: for what has
    /// to compile in a consumer's project that is less strict as well.
    /// </summary>
    public static void AssertTypeChecks(IEnumerable<(string RelativePath, string Contents)> files, string compilerOptions)
        => InWorkFolder(files, $$"""{ "extends": "../../tsconfig.base.json", "compilerOptions": {{compilerOptions}}, "include": ["**/*.ts"] }""", Compile);

    /// <summary>
    /// Compiles the files, runs one of them with Node and returns what it printed. For what a
    /// type check cannot show, such as the request a generated client makes.
    /// </summary>
    /// <param name="files">The generated files and the script.</param>
    /// <param name="script">The script's path among the files, e.g. <c>main.ts</c>.</param>
    public static string Run(IEnumerable<(string RelativePath, string Contents)> files, string script)
    {
        // Compiled to CommonJS, where a relative import needs no file extension, as the
        // generated code writes it for a bundler.
        const string Config = """
            {
              "extends": "../../tsconfig.base.json",
              "compilerOptions": { "noEmit": false, "outDir": "out", "module": "Node16", "moduleResolution": "Node16", "verbatimModuleSyntax": false },
              "include": ["**/*.ts"]
            }
            """;
        return InWorkFolder(files, Config, work =>
        {
            Compile(work);
            var (exitCode, output) = Node(work, Path.Combine("out", Path.ChangeExtension(script, ".js")));
            Xunit.Assert.True(exitCode == 0, $"node {script} failed (exit code {exitCode}):\n{output}");
            return output;
        });
    }

    private static void InWorkFolder(IEnumerable<(string RelativePath, string Contents)> files, string config, Action<string> action)
        => InWorkFolder(files, config, work =>
        {
            action(work);
            return 0;
        });

    private static T InWorkFolder<T>(IEnumerable<(string RelativePath, string Contents)> files, string config, Func<string, T> action)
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
            File.WriteAllText(Path.Combine(work, "tsconfig.json"), config);

            return action(work);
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

    private static void Compile(string work)
    {
        var (exitCode, output) = Node(work, Compiler, "--project", work, "--pretty", "false");
        Xunit.Assert.True(exitCode == 0, $"tsc reported errors (exit code {exitCode}):\n{output}");
    }

    private static (int ExitCode, string Output) Node(string work, params string[] arguments)
    {
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start node.");
        // tsc writes its diagnostics to stdout. Both streams are read while the process runs, so
        // a full pipe cannot block it.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            Xunit.Assert.Fail($"node {arguments[0]} did not finish within {Timeout.TotalMinutes} minutes.");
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
