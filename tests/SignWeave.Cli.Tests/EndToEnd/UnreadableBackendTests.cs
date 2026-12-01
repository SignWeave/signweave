using System.Diagnostics;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #260, against real project folders: a backend that cannot be loaded or compiled well enough to
/// trust a client (not restored, sources missing, a referenced project missing, compiler errors,
/// an SDK that cannot be found) fails the run with an SW9xxx error, for <c>generate</c>,
/// <c>generate --check</c> and <c>inspect</c>, and nothing is written. A healthy backend with
/// warnings or with source generators generates as before; one without controllers and hubs
/// generates with a warning.
/// </summary>
/// <remarks>
/// Each case restores and loads real projects, which takes seconds. The cases are in nested
/// classes, which xunit runs in parallel (#283); every case writes its projects into a folder of
/// its own and restores them into a package folder of its own, so no two share a file.
/// </remarks>
public abstract class UnreadableBackendTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "signweave-unreadable-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    public sealed class Unrestored : UnreadableBackendTests
    {
        [Fact]
        public async Task A_Backend_That_Was_Never_Restored_Fails_And_Says_To_Restore_It_And_Generates_Once_Restored()
        {
            // A DTO in Models inherits from a type in Base, two project references away from the
            // backend. Without a restore the backend sees Models only: the transitive reference comes
            // from the assets file.
            var backend = WriteChain();

            var (exit, stdout, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9003: Backend.csproj: ", stderr, StringComparison.Ordinal);
            // The missing restore is one cause, said once: no SW9004 next to the compiler errors.
            Assert.DoesNotContain("SW9004", stderr, StringComparison.Ordinal);
            Assert.Contains($"dotnet restore \"{backend}\"", stderr, StringComparison.Ordinal);
            Assert.Contains("NotesController.cs(", stderr, StringComparison.Ordinal);
            Assert.Contains("nothing was written", stderr, StringComparison.Ordinal);
            Assert.Equal("", stdout);
            Assert.False(Directory.Exists(OutDir()));

            await RestoreAsync(backend);
            (exit, _, stderr) = await GenerateAsync(backend);

            Assert.True(exit == 0, stderr);
            Assert.Equal("", stderr);
            var schema = File.ReadAllText(Path.Combine(OutDir(), "schema.ts"));
            Assert.Contains("export interface NoteDto {\n    id: number;\n    createdAt: string;\n    text: string;\n}", schema, StringComparison.Ordinal);
            Assert.Contains("export interface Entity {", schema, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_Backend_Without_A_Restore_Whose_Own_Code_Compiles_Fails_On_The_Types_It_Cannot_See()
        {
            // Nothing in the backend's own code needs the base type, so the compiler has no error to
            // report; the DTO would lose its inherited members.
            var backend = WriteChain(controller: """
            [ApiController, Route("notes")]
            public sealed class NotesController : ControllerBase
            {
                [HttpGet] public ActionResult<NoteDto> Get() => Ok();
            }
            """);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.DoesNotContain("SW9003", stderr, StringComparison.Ordinal);
            Assert.Contains("error SW9004: Models.NoteDto: ", stderr, StringComparison.Ordinal);
            Assert.Contains("Base.Entity", stderr, StringComparison.Ordinal);
            Assert.Contains("'Base'", stderr, StringComparison.Ordinal);
            Assert.Contains("dotnet restore", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }
    }

    public sealed class MissingFiles : UnreadableBackendTests
    {
        [Fact]
        public async Task A_Backend_Whose_Source_Files_Are_Gone_Fails()
        {
            var backend = WriteChain();
            await RestoreAsync(backend);
            foreach (var file in Directory.GetFiles(Path.Combine(_root, "Backend"), "*.cs"))
                File.Delete(file);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9005: Backend.csproj: ", stderr, StringComparison.Ordinal);
            // The compiler's complaint about the entry point says nothing more.
            Assert.DoesNotContain("CS5001", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }

        [Fact]
        public async Task A_Backend_Whose_Referenced_Project_Is_Missing_Fails()
        {
            var backend = WriteChain();
            await RestoreAsync(backend);
            File.Delete(Path.Combine(_root, "Base", "Base.csproj"));

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9001: Base.csproj: ", stderr, StringComparison.Ordinal);
            Assert.Contains("error SW9003: Models.csproj: ", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }
    }

    public sealed class ExitCodes : UnreadableBackendTests
    {
        [Fact]
        public async Task Stale_Output_A_Backend_That_Cannot_Be_Read_And_A_Bad_Command_Line_Have_Their_Own_Exit_Codes()
        {
            var backend = WriteChain();
            await RestoreAsync(backend);
            var (exit, _, stderr) = await GenerateAsync(backend);
            Assert.True(exit == 0, stderr);

            // Regenerate and commit: 1.
            File.AppendAllText(Path.Combine(OutDir(), "schema.ts"), "// edited\n");
            Assert.Equal(1, (await GenerateAsync(backend, check: true)).Exit);

            // The backend is broken: 3, also under --check.
            File.AppendAllText(Path.Combine(_root, "Backend", "NotesController.cs"), "public class Broken { int x = ; }\n");
            Assert.Equal(3, (await GenerateAsync(backend, check: true)).Exit);

            // The command line cannot be read: 2, from the tool itself.
            var tool = Process.Start(new ProcessStartInfo("dotnet", $"\"{Path.Combine(AppContext.BaseDirectory, "signweave.dll")}\" generate --no-such-option")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            var errors = tool.StandardError.ReadToEndAsync();
            await tool.StandardOutput.ReadToEndAsync();
            await tool.WaitForExitAsync();
            await errors;
            Assert.Equal(2, tool.ExitCode);

            // A --project that does not exist is an ordinary failure: 1.
            var missing = await GenerateCommand.RunAsync(
                new CliOptions { Project = Path.Combine(_root, "Gone", "Gone.csproj"), Target = "typescript", Out = OutDir() }, new StringWriter(), new StringWriter());
            Assert.Equal(1, missing);
        }
    }

    public sealed class English : UnreadableBackendTests
    {
        [Fact]
        public async Task The_Errors_Are_In_English_Whatever_The_Language_Of_The_Machine()
        {
            // The workspace and its build host report in the UI language; the errors are in English,
            // so a log reads the same on every machine and survives any console encoding.
            var backend = WriteChain();
            await RestoreAsync(backend);
            File.Delete(Path.Combine(_root, "Base", "Base.csproj"));
            var culture = System.Globalization.CultureInfo.CurrentUICulture;
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            string stderr;
            try
            {
                (_, _, stderr) = await GenerateAsync(backend);
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentUICulture = culture;
            }

            Assert.Contains("error SW9001: Base.csproj: Project file not found", stderr, StringComparison.Ordinal);
            Assert.Contains("CS0246: The type or namespace name 'Base' could not be found", stderr, StringComparison.Ordinal);
            Assert.True(stderr.All(c => c < 128), stderr);
        }
    }

    public sealed class CompilerErrors : UnreadableBackendTests
    {
        [Fact]
        public async Task A_Syntax_Error_In_The_Backend_Fails_With_Its_File_And_Line()
        {
            var backend = WriteChain(extra: "public class Broken { int x = ; }\n");
            await RestoreAsync(backend);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9003: Backend.csproj: ", stderr, StringComparison.Ordinal);
            Assert.Contains("NotesController.cs(13,31): CS1525: Invalid expression term ';'", stderr, StringComparison.Ordinal);
            // Restored: the hint is to build, not to restore.
            Assert.DoesNotContain("dotnet restore", stderr, StringComparison.Ordinal);
            Assert.Contains($"dotnet build \"{backend}\"", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }

        [Fact]
        public async Task A_Syntax_Error_In_A_Referenced_Project_Fails()
        {
            var backend = WriteChain();
            File.AppendAllText(Path.Combine(_root, "Base", "Entity.cs"), "public class Broken { int x = ; }\n");
            await RestoreAsync(backend);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9003: Base.csproj: ", stderr, StringComparison.Ordinal);
            Assert.Contains("Entity.cs(4,31): CS1525", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }
    }

    public sealed class MissingSdk : UnreadableBackendTests
    {
        [Fact]
        public async Task An_Sdk_That_Cannot_Be_Found_Fails()
        {
            var backend = WriteChain();
            File.WriteAllText(Path.Combine(_root, "global.json"), "{ \"sdk\": { \"version\": \"9.9.999\", \"rollForward\": \"disable\" } }\n");

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.Equal(3, exit);
            Assert.Contains("error SW9006: Backend.csproj: ", stderr, StringComparison.Ordinal);
            Assert.Contains("global.json", stderr, StringComparison.Ordinal);
            Assert.False(Directory.Exists(OutDir()));
        }
    }

    // The longest cases, in two classes that run side by side.
    public sealed class CheckAndInspect : UnreadableBackendTests
    {
        [Theory]
        [InlineData("unrestored", "SW9003")]
        [InlineData("no-sources", "SW9005")]
        public Task A_Failing_Backend_Fails_The_Check_And_Inspect_And_Leaves_The_Output_As_It_Was(string breakage, string code)
            => FailsTheCheckAndInspectAsync(breakage, code);
    }

    public sealed class CheckAndInspectBroken : UnreadableBackendTests
    {
        [Theory]
        [InlineData("syntax", "SW9003")]
        [InlineData("missing-reference", "SW9001")]
        public Task A_Failing_Backend_Fails_The_Check_And_Inspect_And_Leaves_The_Output_As_It_Was(string breakage, string code)
            => FailsTheCheckAndInspectAsync(breakage, code);
    }

    private async Task FailsTheCheckAndInspectAsync(string breakage, string code)
    {
        var backend = WriteChain();
        await RestoreAsync(backend);
        var (exit, _, stderr) = await GenerateAsync(backend);
        Assert.True(exit == 0, stderr);
        var before = Snapshot();
        await Task.Delay(50);

        switch (breakage)
        {
            case "unrestored":
                foreach (var obj in Directory.GetDirectories(_root, "obj", SearchOption.AllDirectories))
                    Directory.Delete(obj, recursive: true);
                break;
            case "syntax":
                File.AppendAllText(Path.Combine(_root, "Backend", "NotesController.cs"), "public class Broken { int x = ; }\n");
                break;
            case "no-sources":
                foreach (var file in Directory.GetFiles(Path.Combine(_root, "Backend"), "*.cs"))
                    File.Delete(file);
                break;
            case "missing-reference":
                File.Delete(Path.Combine(_root, "Base", "Base.csproj"));
                break;
        }

        (exit, var stdout, stderr) = await GenerateAsync(backend);
        Assert.Equal(3, exit);
        Assert.Contains($"error {code}: ", stderr, StringComparison.Ordinal);
        Assert.Equal("", stdout);
        Assert.Equal(before, Snapshot());

        var check = await GenerateAsync(backend, check: true);
        Assert.Equal(3, check.Exit);
        Assert.Contains($"error {code}: ", check.Stderr, StringComparison.Ordinal);
        // Neither "up to date" nor a list of differing files.
        Assert.Equal("", check.Stdout);
        Assert.DoesNotContain("out of date", check.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());

        var inspectOut = new StringWriter();
        var inspectErr = new StringWriter();
        var inspect = await InspectCommand.RunAsync(new CliOptions { Command = "inspect", Explain = true, Project = backend, Target = "typescript" }, inspectOut, inspectErr);
        Assert.Equal(3, inspect);
        Assert.Contains($"error {code}: ", inspectErr.ToString(), StringComparison.Ordinal);
        Assert.Equal("", inspectOut.ToString());
    }

    public sealed class CompilerWarnings : UnreadableBackendTests
    {
        [Fact]
        public async Task Compiler_Warnings_Do_Not_Fail_The_Run_Also_When_The_Backend_Treats_Them_As_Errors()
        {
            const string warnings = "public class Warn { public void M() { int unused = 1; string s = null; } }\n";
            var backend = WriteChain(extra: warnings);
            await RestoreAsync(backend);

            var (exit, _, stderr) = await GenerateAsync(backend);
            Assert.True(exit == 0, stderr);
            Assert.Equal("", stderr);

            File.WriteAllText(backend, File.ReadAllText(backend).Replace("<Nullable>", "<TreatWarningsAsErrors>true</TreatWarningsAsErrors><Nullable>", StringComparison.Ordinal));
            await RestoreAsync(backend);

            (exit, _, stderr) = await GenerateAsync(backend);
            Assert.True(exit == 0, stderr);
            Assert.Equal("", stderr);
            Assert.Contains("export interface NoteDto {", File.ReadAllText(Path.Combine(OutDir(), "schema.ts")), StringComparison.Ordinal);
        }
    }

    public sealed class SourceGenerators : UnreadableBackendTests
    {
        [Fact]
        public async Task A_Backend_With_Framework_Source_Generators_Generates()
        {
            // The workspace runs the source generators of the SDK, so what they produce is no
            // compiler error: a [GeneratedRegex] method, a JsonSerializerContext, a [LoggerMessage].
            var backend = WriteChain(extra: """
            public static partial class Patterns
            {
                [System.Text.RegularExpressions.GeneratedRegex("^[a-z]+$")]
                public static partial System.Text.RegularExpressions.Regex Lower();
            }

            [System.Text.Json.Serialization.JsonSerializable(typeof(NoteDto))]
            public partial class NotesJsonContext : System.Text.Json.Serialization.JsonSerializerContext
            {
            }

            public static partial class Logs
            {
                [Microsoft.Extensions.Logging.LoggerMessage(1, Microsoft.Extensions.Logging.LogLevel.Information, "Hello {Name}")]
                public static partial void Hello(Microsoft.Extensions.Logging.ILogger logger, string name);
            }

            public static class UsesGenerated
            {
                public static bool IsLower(string s) => Patterns.Lower().IsMatch(s);
                public static object Info() => NotesJsonContext.Default.NoteDto;
            }

            """);
            await RestoreAsync(backend);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.True(exit == 0, stderr);
            Assert.Equal("", stderr);
        }
    }

    public sealed class NothingToGenerate : UnreadableBackendTests
    {
        [Fact]
        public async Task A_Backend_Without_Controllers_And_Hubs_Generates_With_A_Warning()
        {
            var backend = WriteChain();
            File.Delete(Path.Combine(_root, "Backend", "NotesController.cs"));
            await RestoreAsync(backend);

            var (exit, _, stderr) = await GenerateAsync(backend);

            Assert.True(exit == 0, stderr);
            Assert.Contains("warning SW9007: Backend: ", stderr, StringComparison.Ordinal);
            Assert.Contains("--project", stderr, StringComparison.Ordinal);

            // A class library given as --project: it loads, and has nothing to generate.
            var models = Path.Combine(_root, "Models", "Models.csproj");
            (exit, _, stderr) = await GenerateAsync(models);
            Assert.True(exit == 0, stderr);
            Assert.Contains("warning SW9007: Models: ", stderr, StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_Target_Whose_Patterns_Leave_Out_Every_Controller_Generates_With_A_Warning_That_Names_Them()
        {
            var backend = WriteChain();
            await RestoreAsync(backend);
            var config = Path.Combine(_root, "signweave.yaml");
            File.WriteAllText(config, "targets:\n  - name: web\n    adapter: typescript\n    include: [\"Other.**\"]\n");

            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = await GenerateCommand.RunAsync(new CliOptions { Project = backend, Config = config, Target = "web", Out = OutDir() }, stdout, stderr);

            Assert.True(exit == 0, stderr.ToString());
            Assert.Contains("warning SW9007: Backend: ", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains("Other.**", stderr.ToString(), StringComparison.Ordinal);
        }
    }

    private string OutDir() => Path.Combine(_root, "out");

    /// <summary>Every file of the output folder with its content and write time; empty without the folder.</summary>
    private List<string> Snapshot()
        => !Directory.Exists(OutDir())
            ? []
            : Directory.GetFiles(OutDir(), "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(f => $"{f}|{File.GetLastWriteTimeUtc(f):O}|{File.ReadAllText(f)}")
                .ToList();

    private async Task<(int Exit, string Stdout, string Stderr)> GenerateAsync(string project, bool check = false)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(
            new CliOptions { Project = project, Target = "typescript", Out = OutDir(), Check = check }, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private void Write(string relativePath, string contents)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    /// <summary>
    /// Backend → Models → Base, not restored: <c>Models.NoteDto</c> derives from <c>Base.Entity</c>.
    /// <paramref name="extra"/> is appended to the controller's file.
    /// </summary>
    private string WriteChain(string? controller = null, string extra = "")
    {
        Write("Base/Base.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        Write("Base/Entity.cs", "namespace Base;\n\npublic abstract class Entity { public int Id { get; set; } public System.DateTime CreatedAt { get; set; } }\n");
        Write("Models/Models.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Base\Base.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("Models/NoteDto.cs", "namespace Models;\n\npublic sealed class NoteDto : Base.Entity { public string Text { get; set; } = \"\"; }\n");
        Write("Backend/Backend.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <!-- Without views: a Razor generator the run cannot load (a newer SDK's) would make compiler errors a warning (SW9008). -->
                <UseRazorSourceGenerator>false</UseRazorSourceGenerator>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Models\Models.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("Backend/Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            """);
        Write("Backend/NotesController.cs", $$"""
            using Microsoft.AspNetCore.Mvc;
            using Models;

            namespace Backend;

            {{controller ?? """
                [ApiController, Route("notes")]
                public sealed class NotesController : ControllerBase
                {
                    [HttpGet] public ActionResult<NoteDto> Get() => new NoteDto();
                    [HttpGet("base")] public ActionResult<Base.Entity> GetBase() => new NoteDto();
                }
                """}}

            {{extra}}
            """);
        return Path.Combine(_root, "Backend", "Backend.csproj");
    }

    /// <summary>
    /// Restores into a package folder of the case's own, so that cases running in parallel share
    /// no NuGet state. The projects reference no package, so nothing is downloaded into it.
    /// </summary>
    private async Task RestoreAsync(string project)
    {
        var start = new ProcessStartInfo("dotnet", $"restore \"{project}\" --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["NUGET_PACKAGES"] = Path.Combine(_root, ".packages");
        var restore = Process.Start(start)!;
        // Read both streams concurrently so a full stderr pipe can't block the child.
        var errors = restore.StandardError.ReadToEndAsync();
        var output = await restore.StandardOutput.ReadToEndAsync();
        await restore.WaitForExitAsync();
        Assert.True(restore.ExitCode == 0, "dotnet restore failed:\n" + output + await errors);
    }
}
