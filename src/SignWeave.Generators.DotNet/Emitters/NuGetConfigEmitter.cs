using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Emits a sidecar <c>NuGet.config</c> next to the generated csproj that
/// pins the package source list to <c>nuget.org</c> only.
/// </summary>
/// <remarks>
/// MSBuild + NuGet walk upward from a csproj looking for <c>NuGet.config</c>
/// and merge with the user-global <c>%APPDATA%\NuGet\NuGet.Config</c>. If the
/// user-global file lists a private feed (corporate, internal mirror) that
/// requires authentication, restoring the generated client breaks with
/// HTTP 401 even though every package the client needs lives on nuget.org.
/// Dropping a sidecar with <c>&lt;clear /&gt;</c> stops that merge at our
/// boundary so the generated client always restores from public NuGet.
/// </remarks>
internal static class NuGetConfigEmitter
{
    private const string Content =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<configuration>\n"
        + "  <packageSources>\n"
        + "    <!-- Pin to nuget.org only. The generated client depends on first-party\n"
        + "         Microsoft packages (SignalR.Client, System.Text.Json) that are all\n"
        + "         on nuget.org; ignore consumer-machine global feeds that may require\n"
        + "         authentication and would cause restore to fail with 401. -->\n"
        + "    <clear />\n"
        + "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n"
        + "  </packageSources>\n"
        + "</configuration>\n";

    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        _ = model;
        _ = options;
        return new EmittedFile("NuGet.config", Content);
    }
}
