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
    /// <summary>
    /// How long one run of Node may take before it counts as hung. It catches a hang, not a slow
    /// run: the name matrices of Vue and React type-check several hundred programs in one run,
    /// about a minute and a half alone, and more than two minutes while the other test projects
    /// run beside them.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    /// <summary>How often a script that <see cref="Run"/> runs writes down what keeps it alive.</summary>
    private static readonly TimeSpan HangReportInterval = TimeSpan.FromSeconds(30);

    private const string HangReportScript = "hang-report.cjs";

    private const string HangReportFile = "hang-report.json";

    /// <summary>
    /// Loaded before a script that <see cref="Run"/> runs (#303). Every
    /// <see cref="HangReportInterval"/> it writes to a file what keeps Node's event loop alive:
    /// the active, referenced handles with their endpoints (an open socket names the port it is
    /// connected to), and the pending resources, this report's own timer among them. When the script does
    /// not finish, the failure shows the last report. The timer is unref'd, so it never keeps a
    /// script alive itself, and it writes to a file, so a slow run that does finish prints
    /// nothing more than it did.
    /// </summary>
    private const string HangReport = """
        const fs = require("fs");
        const file = process.env.SIGNWEAVE_HANG_REPORT_FILE;
        const every = Number(process.env.SIGNWEAVE_HANG_REPORT_MS);
        if (file && every > 0) {
            const started = Date.now();
            // Without this the report looks up the host name of every socket endpoint.
            process.report.excludeNetwork = true;
            setInterval(() => {
                // A report that cannot be written must not fail a script that would have passed.
                try {
                    const handles = process.report.getReport().libuv
                        .filter((h) => h.is_active && h.is_referenced && h.type !== "loop")
                        .map(({ address, ...rest }) => rest);
                    fs.writeFileSync(file, JSON.stringify({
                        seconds: Math.round((Date.now() - started) / 1000),
                        resources: process.getActiveResourcesInfo(),
                        handles,
                    }, null, 1));
                } catch {}
            }, every).unref();
        }
        """;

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
    /// The flat config the ESLint checks lint with (#336): typescript-eslint's <c>strict</c>
    /// preset, without type information. With <c>noInlineConfig</c> a comment in a file cannot turn
    /// a rule off: ESLint reports every such directive as having no effect, as a warning, which
    /// fails the check through <c>--max-warnings 0</c>. So generated code has to pass as written.
    /// </summary>
    /// <param name="exceptions">
    /// Whether the three documented exceptions apply (docs/reference/generated-output.md), each a
    /// shape the output keeps on purpose:
    /// <list type="bullet">
    /// <item>a type of the backend without members is an empty <c>interface</c>, which
    /// <c>no-empty-object-type</c> reports unless <c>allowInterfaces: "always"</c>;</item>
    /// <item>a generic type that does not use its type parameter keeps it as <c>_T</c> (#301), which
    /// <c>no-unused-vars</c> reports unless <c>varsIgnorePattern: "^_"</c>. The pattern covers
    /// variables and type parameters, not function parameters;</item>
    /// <item>a REST wrapper (<c>use&lt;Controller&gt;Client</c>) has two overloads, so that a call with
    /// an adapter or options that may be undefined does not compile (ADR 0037, decision 8), which
    /// <c>unified-signatures</c> reports unless <c>ignoreOverloadsWithDifferentJSDoc: true</c>: the
    /// two overloads have different JSDoc. So has the entry point of a backend with REST
    /// controllers, whose first overload lets baseUrl be left out next to an adapter (#360). A hub
    /// wrapper's two overloads have different return types, which the rule never reports.</item>
    /// </list>
    /// <see cref="ESLintFindings"/> pins that nothing else needs them.
    /// </param>
    private static string ESLintConfig(bool exceptions) => $$"""
        import { defineConfig } from "eslint/config";
        import tseslint from "typescript-eslint";

        export default defineConfig(
            { ignores: ["eslint.config.mjs"] },
            tseslint.configs.strict,
            { linterOptions: { noInlineConfig: true } },
            {{(exceptions ? Exceptions : "")}}
        );
        """;

    /// <summary>The exceptions of <see cref="ESLintConfig"/>, as docs/reference/generated-output.md shows them.</summary>
    private const string Exceptions = """
        {
                rules: {
                    "@typescript-eslint/no-empty-object-type": ["error", { allowInterfaces: "always" }],
                    "@typescript-eslint/no-unused-vars": ["error", { varsIgnorePattern: "^_" }],
                    "@typescript-eslint/unified-signatures": ["error", { ignoreOverloadsWithDifferentJSDoc: true }],
                },
            },
        """;

    private static string ESLint => Path.Combine(Project, "node_modules", "eslint", "bin", "eslint.js");

    /// <summary>
    /// Why a test that runs ESLint is skipped, or null when it runs: as <see cref="SkipReason"/>,
    /// for ESLint, which a <c>node_modules</c> installed before #336 lacks.
    /// </summary>
    public static string? ESLintSkipReason
        => File.Exists(ESLint) || Environment.GetEnvironmentVariable("CI") is "true" or "1"
            ? null
            : "ESLint is not installed; run `npm ci` in tests/TypeScriptCheck.";

    /// <summary>
    /// Fails with ESLint's output unless the TypeScript files pass typescript-eslint's
    /// <c>strict</c> preset, with the three documented exceptions, without an error or a
    /// warning (#336): a generated client must not fail a project's lint run that includes it.
    /// </summary>
    public static void AssertPassesESLint(IEnumerable<(string RelativePath, string Contents)> files)
    {
        Xunit.Assert.True(File.Exists(ESLint), $"{ESLint} is missing; run `npm ci` in tests/TypeScriptCheck.");
        InWorkFolder([.. files, ("eslint.config.mjs", ESLintConfig(exceptions: true))], """{ "extends": "../../tsconfig.base.json", "include": ["**/*.ts"] }""", work =>
        {
            var (exitCode, output) = Node(work, ESLint, "--max-warnings", "0", "--no-warn-ignored", ".");
            Xunit.Assert.True(exitCode == 0, $"ESLint reported problems (exit code {exitCode}):\n{output}");
        });
    }

    /// <summary>
    /// What the unmodified <c>strict</c> preset reports for the files, without the exceptions of
    /// <see cref="AssertPassesESLint"/>: the file (forward slashes), the line, the rule.
    /// </summary>
    public static IReadOnlyList<(string File, int Line, string? Rule)> ESLintFindings(IEnumerable<(string RelativePath, string Contents)> files)
    {
        Xunit.Assert.True(File.Exists(ESLint), $"{ESLint} is missing; run `npm ci` in tests/TypeScriptCheck.");
        return InWorkFolder([.. files, ("eslint.config.mjs", ESLintConfig(exceptions: false))], """{ "extends": "../../tsconfig.base.json", "include": ["**/*.ts"] }""", work =>
        {
            var output = Path.Combine(work, "eslint.json");
            var (exitCode, text) = Node(work, ESLint, "--no-warn-ignored", "--format", "json", "--output-file", output, ".");
            Xunit.Assert.True(exitCode is 0 or 1 && File.Exists(output), $"ESLint failed (exit code {exitCode}):\n{text}");
            using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(output));
            return report.RootElement.EnumerateArray()
                .SelectMany(file => file.GetProperty("messages").EnumerateArray().Select(message => (
                    File: Path.GetRelativePath(work, file.GetProperty("filePath").GetString()!).Replace('\\', '/'),
                    Line: message.TryGetProperty("line", out var line) ? line.GetInt32() : 0,
                    Rule: message.GetProperty("ruleId").ValueKind == System.Text.Json.JsonValueKind.String ? message.GetProperty("ruleId").GetString() : null)))
                .ToList();
        });
    }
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
            var (exitCode, output) = Node(work, reportHang: true, Path.Combine("out", Path.ChangeExtension(script, ".js")));
            Xunit.Assert.True(exitCode == 0, $"node {script} failed (exit code {exitCode}):\n{output}");
            return output;
        });
    }

    /// <summary>
    /// Type-checks every top-level folder of <paramref name="files"/> as a program of its own,
    /// with the settings of <see cref="AssertTypeChecks(IEnumerable{ValueTuple{string, string}})"/>,
    /// in one run of the compiler, and returns the folders that do not compile with their first
    /// errors. One program per folder: <c>tsc</c> reports no type errors once any file has a
    /// syntax error, so one folder's could hide another's.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FailingFolders(IEnumerable<(string RelativePath, string Contents)> files)
    {
        const string Script = """
            const ts = require(process.argv[2]);
            const path = require("path");
            const fs = require("fs");
            const root = process.argv[3];
            const parsed = ts.getParsedCommandLineOfConfigFile(path.join(root, "tsconfig.json"), {}, { ...ts.sys, onUnRecoverableConfigFileDiagnostic: (d) => { throw new Error(ts.flattenDiagnosticMessageText(d.messageText, " ")); } });
            const host = ts.createCompilerHost(parsed.options);
            const shared = new Map();
            const read = host.getSourceFile;
            host.getSourceFile = (file, language, onError, create) => {
                if (!file.includes("node_modules")) return read(file, language, onError, create);
                if (!shared.has(file)) shared.set(file, read(file, language, onError, create));
                return shared.get(file);
            };
            const walk = (dir) => fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) => e.isDirectory() ? walk(path.join(dir, e.name)) : [path.join(dir, e.name)]);
            for (const entry of fs.readdirSync(root, { withFileTypes: true }).filter((e) => e.isDirectory())) {
                const program = ts.createProgram(walk(path.join(root, entry.name)).filter((f) => f.endsWith(".ts")), parsed.options, host);
                const errors = ts.getPreEmitDiagnostics(program);
                if (errors.length > 0)
                    console.log(entry.name + "\t" + errors.slice(0, 3).map((d) => (d.file ? path.basename(d.file.fileName) + ": " : "") + "TS" + d.code + " " + ts.flattenDiagnosticMessageText(d.messageText, " ")).join(" | "));
            }
            """;
        string? output = null;
        InWorkFolder(
            [.. files, ("check-each.cjs", Script)],
            """{ "extends": "../../tsconfig.base.json", "include": ["**/*.ts"] }""",
            work =>
            {
                var (exitCode, text) = Node(work, Path.Combine(work, "check-each.cjs"), Path.Combine(Project, "node_modules", "typescript"), work);
                Xunit.Assert.True(exitCode == 0, $"check-each.cjs failed (exit code {exitCode}):\n{text}");
                output = text;
            });
        return output!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\t', 2))
            .ToDictionary(parts => parts[0], parts => parts.Length > 1 ? parts[1] : "", StringComparer.Ordinal);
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
        => Node(work, reportHang: false, arguments);

    /// <param name="work">The work folder, where Node runs.</param>
    /// <param name="reportHang">Whether Node loads <see cref="HangReport"/> first.</param>
    /// <param name="arguments">The script or the tool and its arguments.</param>
    private static (int ExitCode, string Output) Node(string work, bool reportHang, params string[] arguments)
    {
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var report = Path.Combine(work, HangReportFile);
        if (reportHang)
        {
            File.WriteAllText(Path.Combine(work, HangReportScript), HangReport);
            start.ArgumentList.Add("--require");
            start.ArgumentList.Add(Path.Combine(work, HangReportScript));
            start.Environment["SIGNWEAVE_HANG_REPORT_FILE"] = report;
            start.Environment["SIGNWEAVE_HANG_REPORT_MS"] = ((int)HangReportInterval.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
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
            process.WaitForExit(TimeSpan.FromSeconds(30));
            // What the script printed before it was stopped, and what kept it alive (#303).
            var printed = Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(30))
                ? (stdout.Result + stderr.Result).Trim()
                : "(the output could not be read)";
            var alive = File.Exists(report) ? File.ReadAllText(report) : "(no report was written)";
            Xunit.Assert.Fail(
                $"node {arguments[0]} did not finish within {Timeout.TotalMinutes} minutes.\n"
                + $"--- what it printed ---\n{printed}\n"
                + $"--- what kept it running (the last report, every {HangReportInterval.TotalSeconds} s) ---\n{alive}");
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

/// <summary>A fact that runs ESLint over generated TypeScript; see <see cref="TypeScriptCheck.ESLintSkipReason"/>.</summary>
internal sealed class ESLintFactAttribute : Xunit.FactAttribute
{
    public ESLintFactAttribute() => Skip = TypeScriptCheck.ESLintSkipReason;
}

/// <summary>A theory that runs ESLint over generated TypeScript; see <see cref="TypeScriptCheck.ESLintSkipReason"/>.</summary>
internal sealed class ESLintTheoryAttribute : Xunit.TheoryAttribute
{
    public ESLintTheoryAttribute() => Skip = TypeScriptCheck.ESLintSkipReason;
}