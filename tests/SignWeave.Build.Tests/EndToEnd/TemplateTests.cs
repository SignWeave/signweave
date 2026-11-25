using Xunit;

namespace SignWeave.Build.Tests.EndToEnd;

/// <summary>
/// Installs the packed SignWeave.Templates into a template hive of its own, creates a project with
/// <c>dotnet new signweave-client</c> against SampleBackend and builds it with the packed
/// SignWeave.Build (#82).
/// </summary>
[Collection(PackedSignWeaveBuildCollection.Name)]
public sealed class TemplateTests
{
    private readonly PackedSignWeaveBuild _package;

    public TemplateTests(PackedSignWeaveBuild package) => _package = package;

    [Theory]
    [InlineData("typescript", "client.ts")]
    [InlineData("vue", "composables/useSampleBackendClient.ts")]
    [InlineData("react", "hooks/useSampleBackendClient.ts")]
    [InlineData("dotnet", "Demo.Api.Client.csproj")]
    public async Task The_Created_Project_Builds_And_Generates_The_Client(string target, string expectedFile)
    {
        // A folder with a space, in a repository with central package management, and the
        // backend named relative to the new project, as one would type it.
        var root = Path.Combine(_package.WorkRoot, "template " + target);
        var hive = await InstallAsync(root);
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"),
            "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
        var project = Path.Combine(root, "Client");
        var backend = Path.GetRelativePath(project, SampleBackend);
        var extra = target == "dotnet" ? " --root-namespace Demo.Api.Client" : "";

        await PackedSignWeaveBuild.RunDotnetAsync(
            $"new signweave-client -o \"{project}\" -n Client --backend \"{backend}\" --target {target}{extra} --debug:custom-hive \"{hive}\" --no-update-check");

        var csproj = Path.Combine(project, "Client.csproj");
        Assert.True(File.Exists(Path.Combine(project, "README.md")));
        Assert.Contains($"- name: {target}", File.ReadAllText(Path.Combine(project, "signweave.yaml")), StringComparison.Ordinal);
        var text = File.ReadAllText(csproj);
        Assert.Contains($"<PackageReference Include=\"SignWeave.Build\" Version=\"{PackedSignWeaveBuild.Version}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("#if", text, StringComparison.Ordinal);

        await BuildAsync(root, csproj);

        var generated = Path.Combine(project, "generated");
        Assert.True(File.Exists(Path.Combine(generated, expectedFile)), $"{expectedFile} was not generated.");
        Assert.True(File.Exists(Path.Combine(generated, ".signweave-manifest.json")));
        if (target == "dotnet")
            Assert.Contains("namespace Demo.Api.Client", File.ReadAllText(Path.Combine(generated, "SampleBackendClient.cs")), StringComparison.Ordinal);

        // The generated files under the project's folder are not compiled into it.
        await BuildAsync(root, csproj);
    }

    [Fact]
    public async Task An_Existing_Config_Is_Used_Instead_Of_A_Starter()
    {
        var root = Path.Combine(_package.WorkRoot, "template-config");
        var hive = await InstallAsync(root);
        File.WriteAllText(Path.Combine(root, "shared.yaml"),
            "targets:\n  - name: typescript\n    exclude: [\"SampleBackend.Ping.**\"]\n");
        var project = Path.Combine(root, "Client");

        await PackedSignWeaveBuild.RunDotnetAsync(
            $"new signweave-client -o \"{project}\" -n Client --backend \"{SampleBackend}\" --config ../shared.yaml --out ../web/api --debug:custom-hive \"{hive}\" --no-update-check");

        Assert.False(File.Exists(Path.Combine(project, "signweave.yaml")));
        await BuildAsync(root, Path.Combine(project, "Client.csproj"));

        var restClient = File.ReadAllText(Path.Combine(root, "web", "api", "rest-client.ts"));
        Assert.Contains("createRestaurantsClient", restClient, StringComparison.Ordinal);
        Assert.DoesNotContain("createPingClient", restClient, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Packed_Template_Json_Is_The_Source_With_The_Version()
    {
        using var package = System.IO.Compression.ZipFile.OpenRead(_package.TemplatesPackagePath);
        using var reader = new StreamReader(package.GetEntry("content/signweave-client/.template.config/template.json")!.Open());
        var packed = reader.ReadToEnd();
        var source = File.ReadAllText(Path.Combine(_package.RepoRoot, "src", "SignWeave.Templates", "templates", "signweave-client", ".template.config", "template.json"));

        Assert.Equal(source.Replace("@SignWeaveVersion@", PackedSignWeaveBuild.Version, StringComparison.Ordinal).TrimEnd(), packed.TrimEnd());
        using var json = System.Text.Json.JsonDocument.Parse(packed);
        Assert.Equal(PackedSignWeaveBuild.Version, json.RootElement.GetProperty("symbols").GetProperty("signweaveVersion").GetProperty("defaultValue").GetString());
    }

    [Fact]
    public void The_Package_Has_A_Readme()
    {
        using var package = System.IO.Compression.ZipFile.OpenRead(_package.TemplatesPackagePath);
        var nuspec = package.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        using var reader = new StreamReader(nuspec.Open());
        Assert.Contains("<readme>README.md</readme>", reader.ReadToEnd(), StringComparison.Ordinal);
        Assert.Contains(package.Entries, e => e.FullName == "README.md");
    }

    private string SampleBackend => Path.Combine(_package.RepoRoot, "samples", "SampleBackend", "SampleBackend.csproj");

    /// <summary>A hive of its own, so nothing is installed for the user, and a NuGet config with the local feed.</summary>
    private async Task<string> InstallAsync(string root)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "nuget.config"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<configuration>\n"
            + "  <packageSources>\n"
            + "    <clear />\n"
            + "    <add key=\"local\" value=\"" + _package.FeedDir + "\" />\n"
            + "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n"
            + "  </packageSources>\n"
            + "</configuration>\n");
        var hive = Path.Combine(root, "hive");
        // dotnet new install exits with 0 also when the package holds no template it can read;
        // the template is installed when it is listed.
        var (exitCode, output) = await PackedSignWeaveBuild.RunDotnetAllowingFailureAsync(
            $"new install \"{_package.TemplatesPackagePath}\" --debug:custom-hive \"{hive}\"");
        Assert.True(exitCode == 0 && output.Contains("signweave-client", StringComparison.Ordinal),
            $"dotnet new install did not install signweave-client (exit code {exitCode}):\n{output}");
        return hive;
    }

    private async Task BuildAsync(string root, string project)
        => await PackedSignWeaveBuild.RunDotnetAsync(
            $"build \"{project}\" --configfile \"{Path.Combine(root, "nuget.config")}\" --nologo -p:RestorePackagesPath=\"{Path.Combine(_package.WorkRoot, "packages")}\"");
}
