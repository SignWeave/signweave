using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// Which of the messages MSBuildWorkspace reports while loading are load problems (SW9001/SW9002),
/// and which say nothing about the load (#149, #150).
/// </summary>
public sealed class WorkspaceDiagnosticsTests : IDisposable
{
    private const string WebPath = @"C:\src\app\Web\Web.csproj";
    private const string LibPath = @"C:\src\app\Lib\Lib.csproj";

    private static readonly DesignTimeBuildCheck NoBuildExpected =
        (path, _, _) => throw new InvalidOperationException($"No design-time build expected, but '{path}' was checked.");

    private readonly AdhocWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    // #149 — Roslyn warns about every reference to a library that produces no reference assembly.

    [Fact]
    public async Task A_Reference_To_A_Library_Without_A_Reference_Assembly_Is_Not_A_Load_Warning()
    {
        var loaded = Load(libReferenceAssembly: null);

        var diagnostics = await Collect(loaded, NoBuildExpected, MissingMetadataReference(loaded));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Reference_Whose_Reference_Assembly_Is_Missing_From_The_Compilation_Stays_A_Load_Warning()
    {
        var loaded = Load(libReferenceAssembly: @"C:\src\app\Lib\obj\Debug\net10.0\ref\Lib.dll");

        var diagnostic = Assert.Single(await Collect(loaded, NoBuildExpected, MissingMetadataReference(loaded)));

        Assert.Equal("SW9002", diagnostic.Code);
        Assert.Equal("Lib.csproj", diagnostic.Subject);
    }

    [Fact]
    public async Task A_Reference_To_A_Multi_Targeted_Library_Stays_A_Load_Warning()
    {
        // Roslyn picks the first target when none matches, and with several that pick can be wrong.
        var loaded = Load(libReferenceAssembly: null, libIsMultiTargeted: true);

        var diagnostic = Assert.Single(await Collect(loaded, NoBuildExpected, MissingMetadataReference(loaded)));

        Assert.Equal("SW9002", diagnostic.Code);
    }

    [Fact]
    public async Task A_Warning_About_A_Project_The_Reporting_Project_Does_Not_Reference_Stays_A_Load_Warning()
    {
        var loaded = Load(libReferenceAssembly: null, webReferencesLib: false);

        var diagnostic = Assert.Single(await Collect(loaded, NoBuildExpected, MissingMetadataReference(loaded)));

        Assert.Equal("SW9002", diagnostic.Code);
    }

    // #150 — Roslyn reports every MSBuild log entry of the design-time build as a failure, warnings included.

    [Fact]
    public async Task An_MSBuild_Message_Of_A_Project_Whose_Design_Time_Build_Has_No_Error_Is_Not_Reported()
    {
        var loaded = Load();
        var checkedProjects = new List<(string Path, bool MultiTargeted)>();

        var diagnostics = await Collect(
            loaded,
            (path, multiTargeted, _) =>
            {
                checkedProjects.Add((path, multiTargeted));
                return Task.FromResult(true);
            },
            MSBuildMessage(WebPath, "Package 'Contoso.Imaging' 3.1.5 has a known high severity vulnerability"));

        Assert.Empty(diagnostics);
        Assert.Equal([(WebPath, false)], checkedProjects);
    }

    [Fact]
    public async Task An_MSBuild_Message_Of_A_Project_Whose_Design_Time_Build_Fails_Is_A_Load_Failure()
    {
        var loaded = Load();
        var message = MSBuildMessage(WebPath, "Assets file 'project.assets.json' not found. Run a NuGet package restore.");

        var diagnostic = Assert.Single(await Collect(loaded, (_, _, _) => Task.FromResult(false), message));

        Assert.Equal("SW9001", diagnostic.Code);
        Assert.Equal("Web.csproj", diagnostic.Subject);
        Assert.Equal(message.Message, diagnostic.Message);
    }

    [Fact]
    public async Task The_Design_Time_Build_Of_A_Project_Is_Checked_Once()
    {
        var loaded = Load();
        var checks = 0;

        var diagnostics = await Collect(
            loaded,
            (_, _, _) =>
            {
                Interlocked.Increment(ref checks);
                return Task.FromResult(true);
            },
            MSBuildMessage(WebPath, "first warning"),
            MSBuildMessage(WebPath, "second warning"));

        Assert.Empty(diagnostics);
        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task A_Multi_Targeted_Project_Is_Checked_As_Such()
    {
        var loaded = Load(libIsMultiTargeted: true);
        var checkedProjects = new List<(string Path, bool MultiTargeted)>();

        await Collect(
            loaded,
            (path, multiTargeted, _) =>
            {
                checkedProjects.Add((path, multiTargeted));
                return Task.FromResult(true);
            },
            MSBuildMessage(LibPath, "a warning"));

        Assert.Equal([(LibPath, true)], checkedProjects);
    }

    [Fact]
    public async Task A_Failure_That_Names_No_Loaded_Project_Is_A_Load_Failure_Without_A_Build()
    {
        var loaded = Load();
        var failure = new WorkspaceDiagnostic(WorkspaceDiagnosticKind.Failure, @"Project file not found: 'C:\src\app\Gone\Gone.csproj'");

        var diagnostic = Assert.Single(await Collect(loaded, NoBuildExpected, failure));

        Assert.Equal("SW9001", diagnostic.Code);
        Assert.Equal("Gone.csproj", diagnostic.Subject);
    }

    [Fact]
    public async Task Kept_Diagnostics_Stay_In_The_Order_The_Workspace_Reported_Them()
    {
        var loaded = Load(libReferenceAssembly: @"C:\src\app\Lib\obj\ref\Lib.dll");

        var diagnostics = await Collect(
            loaded,
            (path, _, _) => Task.FromResult(path != WebPath),
            MSBuildMessage(WebPath, "a real error"),
            MSBuildMessage(LibPath, "only a warning"),
            MissingMetadataReference(loaded));

        Assert.Equal(["SW9001", "SW9002"], diagnostics.Select(d => d.Code));
    }

    private sealed record Loaded(Solution Solution, ProjectId Web);

    private Loaded Load(string? libReferenceAssembly = null, bool webReferencesLib = true, bool libIsMultiTargeted = false)
    {
        var web = ProjectId.CreateNewId();
        var lib = ProjectId.CreateNewId();
        var solution = _workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(
                lib, VersionStamp.Default, "Lib", "Lib", LanguageNames.CSharp, filePath: LibPath, outputRefFilePath: libReferenceAssembly))
            .AddProject(ProjectInfo.Create(
                web, VersionStamp.Default, "Web", "Web", LanguageNames.CSharp, filePath: WebPath,
                projectReferences: webReferencesLib ? [new ProjectReference(lib)] : []));
        if (libIsMultiTargeted)
        {
            solution = solution.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(), VersionStamp.Default, "Lib(net10.0)", "Lib", LanguageNames.CSharp, filePath: LibPath));
        }
        return new Loaded(solution, web);
    }

    private static Task<IReadOnlyList<SignWeave.Core.Diagnostics.SignWeaveDiagnostic>> Collect(
        Loaded loaded, DesignTimeBuildCheck check, params WorkspaceDiagnostic[] reported)
        => WorkspaceDiagnostics.CollectAsync(reported, loaded.Solution, check, CancellationToken.None);

    /// <summary>The warning of MSBuildProjectLoader for a project reference it could not match to a /reference: path.</summary>
    private static WorkspaceDiagnostic MissingMetadataReference(Loaded loaded)
        => new ProjectDiagnostic(
            WorkspaceDiagnosticKind.Warning,
            "Found project reference without a matching metadata reference: " + LibPath,
            loaded.Web);

    /// <summary>The failure MSBuildWorkspace reports for an MSBuild log entry; it has the same shape for a warning and an error.</summary>
    private static WorkspaceDiagnostic MSBuildMessage(string projectPath, string text)
        => new(WorkspaceDiagnosticKind.Failure, $"Msbuild failed when processing the file '{projectPath}' with message: {text}");
}
