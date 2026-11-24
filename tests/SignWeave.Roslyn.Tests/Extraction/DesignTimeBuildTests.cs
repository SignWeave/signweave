using SignWeave.Roslyn.Extraction;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #169: the re-build of #150 is a <c>dotnet msbuild</c> child process. It must not inherit the
/// variables MSBuildLocator set in the tool's process for the SDK it registered, because the SDK
/// the child runs can be another one.
/// </summary>
[Collection(ProcessEnvironmentCollection.Name)]
public sealed class DesignTimeBuildTests
{
    [Fact]
    public void The_Re_Build_Starts_Without_The_Variables_This_Process_Has()
    {
        // What MSBuildLocator does in the tool's process when it registers an SDK.
        string[] names = ["MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath"];
        var before = names.Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            foreach (var name in names)
                Environment.SetEnvironmentVariable(name, before[Array.IndexOf(names, name)] ?? @"C:\dotnet\sdk\10.0.404");

            var startInfo = DesignTimeBuild.CreateStartInfo(Path.Combine(Path.GetTempPath(), "App", "App.csproj"), multiTargeted: false);

            Assert.DoesNotContain(startInfo.Environment.Keys, key => names.Contains(key, StringComparer.OrdinalIgnoreCase));
            Assert.Contains("PATH", startInfo.Environment.Keys, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            for (var i = 0; i < names.Length; i++)
                Environment.SetEnvironmentVariable(names[i], before[i]);
        }
    }

    [Fact]
    public void The_Child_Does_Not_Inherit_The_Registered_Sdks_Variables()
    {
        var environment = new Dictionary<string, string?>
        {
            ["MSBUILD_EXE_PATH"] = @"C:\dotnet\sdk\10.0.404\MSBuild.dll",
            ["MSBuildExtensionsPath"] = @"C:\dotnet\sdk\10.0.404",
            ["MSBuildSDKsPath"] = @"C:\dotnet\sdk\10.0.404\Sdks",
            ["DOTNET_HOST_PATH"] = @"C:\dotnet\dotnet.exe",
            ["PATH"] = @"C:\dotnet",
        };

        DesignTimeBuild.RemoveLocatorVariables(environment);

        Assert.Equal(["DOTNET_HOST_PATH", "PATH"], environment.Keys.Order());
    }

    [Fact]
    public void The_Variables_Are_Found_Whatever_Their_Case()
    {
        // Windows hands the names over in the case they were set with.
        var environment = new Dictionary<string, string?>
        {
            ["MSBuildSdksPath"] = "a",
            ["MSBUILDEXTENSIONSPATH"] = "b",
            ["msbuild_exe_path"] = "c",
        };

        DesignTimeBuild.RemoveLocatorVariables(environment);

        Assert.Empty(environment);
    }
}

/// <summary>
/// For tests that change this process's environment variables. Other tests start child processes
/// that inherit them, so these run alone.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "Process environment";
}
