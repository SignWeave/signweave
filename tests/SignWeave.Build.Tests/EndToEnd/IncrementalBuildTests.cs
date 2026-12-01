using Xunit;

namespace SignWeave.Build.Tests.EndToEnd;

/// <summary>
/// Builds a consumer of the packed SignWeave.Build again and again and checks when
/// <c>SignWeaveGenerate</c> extracts and when it is skipped (#75). The backend is a small one
/// written into the temp folder, with a referenced library, so its files can be touched.
/// </summary>
public sealed class IncrementalBuildTests(PackedSignWeaveBuild package) : IncrementalBuild(package), IClassFixture<PackedSignWeaveBuild>
{
    [Fact]
    public async Task A_Multi_Targeted_Consumer_Generates_Once()
    {
        var root = Path.Combine(Package.WorkRoot, "multi-targeted");
        // The library is multi-targeted too: its Compile items are read per framework.
        var consumer = WriteConsumer(root, "net8.0;net10.0", multiTargetedLibrary: true);
        await PackedSignWeaveBuild.RunDotnetAsync($"build \"{Path.Combine(root, "Backend", "Backend.csproj")}\" --nologo");

        var output = await BuildAsync(consumer.Project);
        Assert.Single(Lines(output, Generating));
        Assert.True(File.Exists(Path.Combine(consumer.Output, "schema.ts")));

        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // One framework on its own generates too, into the same stamp.
        EditCode(Path.Combine(root, "Backend", "NotesController.cs"));
        Assert.Single(Lines(await BuildAsync(consumer.Project, "-f net8.0"), Generating));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        EditCode(Path.Combine(root, "Library", "Note.cs"));
        Assert.Single(Lines(await BuildAsync(consumer.Project), Generating));

        // A folder under the library's is not one of its inputs.
        Directory.CreateDirectory(Path.Combine(root, "Library", "Nested"));
        File.WriteAllText(Path.Combine(root, "Library", "Nested", "Nested.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        File.WriteAllText(Path.Combine(root, "Library", "Nested", "Other.cs"), "// not compiled into Library\n");
        File.WriteAllText(Path.Combine(root, "Library", "Library.csproj"),
            File.ReadAllText(Path.Combine(root, "Library", "Library.csproj")).Replace("</Project>", "  <ItemGroup><Compile Remove=\"Nested/**\" /></ItemGroup>\n</Project>", StringComparison.Ordinal));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        File.AppendAllText(Path.Combine(root, "Library", "Nested", "Other.cs"), "// still not\n");
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));
    }

    [Fact]
    public async Task A_Multi_Targeted_Backend_With_A_Linked_File_Is_Read_Per_Framework()
    {
        var root = Path.Combine(Package.WorkRoot, "multi-targeted-backend");
        var consumer = WriteConsumer(root, "net10.0");
        // A backend for two frameworks, without project references, with a file from outside its folder.
        File.WriteAllText(Path.Combine(root, "Backend", "Backend.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n"
            + "  <PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n"
            + "  <ItemGroup><Compile Include=\"..\\Shared\\*.cs\" Link=\"Shared\\%(Filename)%(Extension)\" /></ItemGroup>\n"
            + "</Project>\n");
        File.WriteAllText(Path.Combine(root, "Backend", "NotesController.cs"),
            "using Microsoft.AspNetCore.Mvc;\n\nnamespace Backend;\n\n"
            + "[ApiController, Route(\"notes\")]\n"
            + "public sealed class NotesController : ControllerBase\n"
            + "{\n"
            + "    [HttpGet]\n"
            + "    public ActionResult<Part> Get() => new Part(\"hello\");\n"
            + "}\n");
        var shared = Path.Combine(root, "Shared", "Part.cs");
        Write(shared, "namespace Backend;\n\npublic sealed record Part(string Name);\n");
        await PackedSignWeaveBuild.RunDotnetAsync($"build \"{Path.Combine(root, "Backend", "Backend.csproj")}\" --nologo");

        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // The new member has a default, so the backend still compiles (#260).
        File.WriteAllText(shared, "namespace Backend;\n\npublic sealed record Part(string Name, int Count = 0);\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.Contains("count: number", File.ReadAllText(Path.Combine(consumer.Output, "schema.ts")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Backend_That_Does_Not_Exist_Fails_With_The_Tasks_Message()
    {
        var root = Path.Combine(Package.WorkRoot, "missing-backend");
        var consumer = WriteConsumer(root, "net10.0");
        File.WriteAllText(consumer.Project, File.ReadAllText(consumer.Project).Replace("..\\Backend\\Backend.csproj", "..\\Gone\\Gone.csproj", StringComparison.Ordinal));

        var (exitCode, output) = await PackedSignWeaveBuild.RunDotnetAllowingFailureAsync(
            $"build \"{consumer.Project}\" --configfile \"{NuGetConfig}\" --nologo -p:RestorePackagesPath=\"{PackagesDir}\"");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("SignWeave: BackendProject not found", output, StringComparison.Ordinal);
        Assert.DoesNotContain("MSB4184", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Backend_That_Was_Never_Restored_Fails_The_Build_With_A_Code_And_Writes_No_Stamp()
    {
        // #260: the library's type derives from one of a project the backend references only
        // through the library, which without a restore the backend does not see.
        var root = Path.Combine(Package.WorkRoot, "unrestored-backend");
        var consumer = WriteConsumer(root, "net10.0");
        Write(Path.Combine(root, "Base", "Base.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + "  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup>\n"
            + "</Project>\n");
        Write(Path.Combine(root, "Base", "Entity.cs"), "namespace Base;\n\npublic abstract record Entity(int Id);\n");
        File.WriteAllText(Path.Combine(root, "Library", "Library.csproj"),
            File.ReadAllText(Path.Combine(root, "Library", "Library.csproj")).Replace(
                "</Project>", "  <ItemGroup><ProjectReference Include=\"..\\Base\\Base.csproj\" /></ItemGroup>\n</Project>", StringComparison.Ordinal));
        Write(Path.Combine(root, "Library", "Note.cs"), "namespace Library;\n\npublic sealed record Note(string Text) : Base.Entity(1);\n");

        for (var i = 0; i < 2; i++)
        {
            var (exitCode, output) = await PackedSignWeaveBuild.RunDotnetAllowingFailureAsync(
                $"build \"{consumer.Project}\" --configfile \"{NuGetConfig}\" --nologo -p:RestorePackagesPath=\"{PackagesDir}\"");

            Assert.True(exitCode != 0, $"build {i + 1} passed:\n{output}");
            // The backend's own code needs the base type (CS0012), so it is SW9003, with the restore hint.
            Assert.Contains("error SW9003", output, StringComparison.Ordinal);
            Assert.Contains("dotnet restore", output, StringComparison.Ordinal);
            Assert.False(File.Exists(consumer.Stamp));
            Assert.False(File.Exists(Path.Combine(consumer.Output, "schema.ts")));
        }

        // Restored, the next build generates the whole record.
        await PackedSignWeaveBuild.RunDotnetAsync($"restore \"{Path.Combine(root, "Backend", "Backend.csproj")}\"");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.True(File.Exists(consumer.Stamp));
        Assert.Contains("id: number;", File.ReadAllText(Path.Combine(consumer.Output, "schema.ts")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Design_Time_Build_Does_Not_Generate_And_Reports_The_Inputs_To_The_Ide()
    {
        var root = Path.Combine(Package.WorkRoot, "design-time");
        var consumer = WriteConsumer(root, "net10.0");
        await PackedSignWeaveBuild.RunDotnetAsync($"restore \"{consumer.Project}\" --configfile \"{NuGetConfig}\" -p:RestorePackagesPath=\"{PackagesDir}\"");

        // What Visual Studio runs for a design-time build, with its targets for the up-to-date
        // check standing in as the target the SDK alone does not have.
        var output = await PackedSignWeaveBuild.RunDotnetAsync(
            $"msbuild \"{consumer.Project}\" -nologo -v:n -p:DesignTimeBuild=true -p:SkipCompilerExecution=true -p:ProvideCommandLineArgs=true "
            + $"-p:RestorePackagesPath=\"{PackagesDir}\" -t:CoreCompile;SignWeaveCollectUpToDateCheckInput;SignWeaveCollectUpToDateCheckBuilt "
            + "-getItem:UpToDateCheckInput -getItem:UpToDateCheckBuilt");

        Assert.DoesNotContain(Generating, output);
        Assert.False(File.Exists(Path.Combine(consumer.Output, "schema.ts")));
        var json = Unescape(output);
        Assert.Contains(Path.Combine(root, "Backend", "NotesController.cs"), json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.Combine(root, "Library", "Note.cs"), json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.Combine(root, "Backend", "Backend.csproj"), json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(consumer.Config, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(consumer.Stamp, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Set\": \"SignWeave\"", output, StringComparison.Ordinal);
    }
}

/// <summary>
/// The one test of <see cref="IncrementalBuildTests"/> that goes through every input of the
/// target, in a class of its own so it runs in parallel with the others (#279).
/// </summary>
public sealed class IncrementalBuildInputTests(PackedSignWeaveBuild package) : IncrementalBuild(package), IClassFixture<PackedSignWeaveBuild>
{
    [Fact]
    public async Task An_Unchanged_Backend_Skips_Extraction_And_Each_Input_Regenerates()
    {
        var root = Path.Combine(Package.WorkRoot, "incremental");
        var consumer = WriteConsumer(root, "net10.0");
        await PackedSignWeaveBuild.RunDotnetAsync($"build \"{Path.Combine(root, "Backend", "Backend.csproj")}\" --nologo");

        // First build: generates, and leaves a stamp in obj/.
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        var schema = Path.Combine(consumer.Output, "schema.ts");
        Assert.True(File.Exists(schema));
        Assert.True(File.Exists(consumer.Stamp));

        // Nothing changed: the target is skipped, nothing is extracted.
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // A file only touched is no change.
        Touch(Path.Combine(root, "Backend", "NotesController.cs"));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // A source file of the backend.
        EditCode(Path.Combine(root, "Backend", "NotesController.cs"));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // A source file of a project the backend references.
        EditCode(Path.Combine(root, "Library", "Note.cs"));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));

        // The backend's project file.
        EditXml(Path.Combine(root, "Backend", "Backend.csproj"));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));

        // The config.
        File.AppendAllText(consumer.Config, "# changed\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // A generated file was deleted, or edited by hand.
        File.Delete(schema);
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.True(File.Exists(schema));
        var generatedSchema = File.ReadAllText(schema);
        File.AppendAllText(schema, "// edited\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.Equal(generatedSchema, File.ReadAllText(schema));
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // A file of the backend deleted: its type leaves the client.
        var extra = Path.Combine(root, "Backend", "ExtraController.cs");
        File.WriteAllText(extra, "using Microsoft.AspNetCore.Mvc;\n\nnamespace Backend;\n\n[ApiController, Route(\"extra\")]\npublic sealed class ExtraController : ControllerBase\n{\n    [HttpGet]\n    public ActionResult<string> Get() => \"x\";\n}\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.Contains("createExtraClient", File.ReadAllText(Path.Combine(consumer.Output, "rest-client.ts")), StringComparison.Ordinal);
        File.Delete(extra);
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        Assert.DoesNotContain("createExtraClient", File.ReadAllText(Path.Combine(consumer.Output, "rest-client.ts")), StringComparison.Ordinal);

        // A file copied in with an old time, as a branch switch or an archive leaves it.
        var controller = Path.Combine(root, "Backend", "NotesController.cs");
        var before = File.GetLastWriteTimeUtc(controller);
        File.WriteAllText(controller, File.ReadAllText(controller).Replace("Forget()", "ForgetAll()", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(controller, before.AddDays(-30));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));

        // A Directory.Build.props above a project, and its restore result.
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), "<Project />\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
        File.AppendAllText(Path.Combine(root, "Library", "obj", "project.assets.json"), "\n");
        Assert.Contains(Generating, await BuildAsync(consumer.Project));

        // Another value of the item's metadata (here through a property the project passes on).
        var other = Path.Combine(consumer.Directory, "other");
        Assert.Contains(Generating, await BuildAsync(consumer.Project, $"-p:ClientOut=\"{other}\""));
        Assert.True(File.Exists(Path.Combine(other, "schema.ts")));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));

        // The warnings are reported by a build that skips generating too, so a warning made an
        // error fails every build, with each way of making it one.
        Assert.Contains("warning SW2006", await BuildAsync(consumer.Project), StringComparison.Ordinal);
        Assert.Contains("warning SW2006", await BuildAsync(consumer.Project), StringComparison.Ordinal);
        foreach (var asError in new[] { "-p:MSBuildWarningsAsErrors=SW2006", "-warnaserror", "-warnaserror:SW2006" })
        {
            EditCode(controller);
            for (var i = 0; i < 2; i++)
            {
                var (exitCode, failed) = await PackedSignWeaveBuild.RunDotnetAllowingFailureAsync(
                    $"build \"{consumer.Project}\" --configfile \"{NuGetConfig}\" --nologo -p:RestorePackagesPath=\"{PackagesDir}\" {asError}");
                Assert.True(exitCode != 0, $"build {i + 1} with {asError} passed:\n{failed}");
                Assert.Contains("error SW2006", failed, StringComparison.Ordinal);
            }
        }
        Assert.DoesNotContain(Generating, await BuildAsync(consumer.Project));

        // --no-incremental generates again.
        Assert.Contains(Generating, await BuildAsync(consumer.Project, "--no-incremental"));

        // Clean removes the stamp, not the generated files; the next build generates.
        await PackedSignWeaveBuild.RunDotnetAsync($"clean \"{consumer.Project}\" --nologo -p:RestorePackagesPath=\"{PackagesDir}\"");
        Assert.False(File.Exists(consumer.Stamp));
        Assert.True(File.Exists(schema));
        Assert.Contains(Generating, await BuildAsync(consumer.Project));
    }
}

/// <summary>The consumer and backend the incremental build tests write and build.</summary>
public abstract class IncrementalBuild
{
    /// <summary>What the task logs when it extracts; a skipped target logs nothing.</summary>
    protected const string Generating = "SignWeave: generating";

    private readonly PackedSignWeaveBuild _package;

    protected IncrementalBuild(PackedSignWeaveBuild package) => _package = package;

    protected PackedSignWeaveBuild Package => _package;

    protected string PackagesDir => Path.Combine(_package.WorkRoot, "packages");

    protected string NuGetConfig => Path.Combine(_package.WorkRoot, $"nuget.incremental.{GetType().Name}.config");

    protected async Task<string> BuildAsync(string project, string extra = "")
        => await PackedSignWeaveBuild.RunDotnetAsync(
            $"build \"{project}\" --configfile \"{NuGetConfig}\" --nologo -v:n -p:RestorePackagesPath=\"{PackagesDir}\" {extra}");

    protected static IEnumerable<string> Lines(string output, string text)
        => output.Split('\n').Where(l => l.Contains(text, StringComparison.Ordinal));

    protected static string Unescape(string json) => json.Replace("\\\\", "\\", StringComparison.Ordinal);

    /// <summary>A newer write time and the same content.</summary>
    protected static void Touch(string path) => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));

    private static int _edits;

    /// <summary>Another content, which changes nothing the generator reads.</summary>
    protected static void EditCode(string path) => File.AppendAllText(path, $"// edit {Interlocked.Increment(ref _edits)}\n");

    protected static void EditXml(string path) => File.AppendAllText(path, $"<!-- edit {Interlocked.Increment(ref _edits)} -->\n");

    protected sealed record Consumer(string Directory, string Project, string Output, string Config, string Stamp);

    protected Consumer WriteConsumer(string root, string targetFrameworks, bool multiTargetedLibrary = false)
    {
        File.WriteAllText(NuGetConfig,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<configuration>\n"
            + "  <packageSources>\n"
            + "    <clear />\n"
            + "    <add key=\"local\" value=\"" + _package.FeedDir + "\" />\n"
            + "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n"
            + "  </packageSources>\n"
            + "</configuration>\n");

        // A library with the backend's types, and a backend that references it.
        Write(Path.Combine(root, "Library", "Library.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + (multiTargetedLibrary
                ? "  <PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks><Nullable>enable</Nullable></PropertyGroup>\n"
                : "  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup>\n")
            + "</Project>\n");
        Write(Path.Combine(root, "Library", "Note.cs"),
            "namespace Library;\n\npublic sealed record Note(string Text);\n");
        Write(Path.Combine(root, "Backend", "Backend.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n"
            + "  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n"
            + "  <ItemGroup><ProjectReference Include=\"..\\Library\\Library.csproj\" /></ItemGroup>\n"
            + "</Project>\n");
        Write(Path.Combine(root, "Backend", "Program.cs"),
            "var builder = WebApplication.CreateBuilder(args);\n"
            + "builder.Services.AddControllers();\n"
            + "var app = builder.Build();\n"
            + "app.MapControllers();\n"
            + "app.Run();\n");
        Write(Path.Combine(root, "Backend", "NotesController.cs"),
            "using Library;\nusing Microsoft.AspNetCore.Mvc;\n\nnamespace Backend;\n\n"
            + "[ApiController, Route(\"notes\")]\n"
            + "public sealed class NotesController : ControllerBase\n"
            + "{\n"
            + "    [HttpGet]\n"
            + "    public ActionResult<Note> Get() => new Note(\"hello\");\n\n"
            + "    [HttpDelete]\n"
            + "    public IActionResult Forget() => NoContent();   // SW2006\n"
            + "}\n");

        var directory = Path.Combine(root, "Client");
        var config = Path.Combine(directory, "signweave.yaml");
        Write(config, "targets:\n  - name: web\n    adapter: typescript\n");
        var multi = targetFrameworks.Contains(';', StringComparison.Ordinal);
        var project = Path.Combine(directory, "Client.csproj");
        Write(project,
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + "  <PropertyGroup>\n"
            + (multi ? $"    <TargetFrameworks>{targetFrameworks}</TargetFrameworks>\n" : $"    <TargetFramework>{targetFrameworks}</TargetFramework>\n")
            + "    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>\n"
            + "    <IsPackable>false</IsPackable>\n"
            + "    <NoWarn>$(NoWarn);CS2008</NoWarn>\n"
            + "    <ClientOut Condition=\"'$(ClientOut)' == ''\">$(MSBuildProjectDirectory)\\generated</ClientOut>\n"
            + "  </PropertyGroup>\n"
            + "  <ItemGroup>\n"
            + "    <Compile Remove=\"**/*.cs\" />\n"
            + "    <PackageReference Include=\"SignWeave.Build\" Version=\"" + PackedSignWeaveBuild.Version + "\" />\n"
            + "    <SignWeaveBackend Include=\"..\\Backend\\Backend.csproj\">\n"
            + "      <GeneratorTarget>web</GeneratorTarget>\n"
            + "      <Config>$(MSBuildProjectDirectory)\\signweave.yaml</Config>\n"
            + "      <OutputDir>$(ClientOut)</OutputDir>\n"
            + "    </SignWeaveBackend>\n"
            + "  </ItemGroup>\n"
            + "</Project>\n");

        return new Consumer(directory, project, Path.Combine(directory, "generated"), config,
            Path.Combine(directory, "obj", "Client.signweave.stamp"));
    }

    protected static void Write(string path, string contents)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }
}
