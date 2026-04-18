using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Emits a sidecar <c>Directory.Build.props</c> next to the generated csproj
/// that shields the generated client from MSBuild properties inherited from
/// the consumer's repo — specifically Central Package Management, which
/// forbids the inline <c>Version=</c> attributes on the generated csproj's
/// <c>PackageReference</c> elements.
/// </summary>
/// <remarks>
/// MSBuild walks upward from a csproj and imports the first
/// <c>Directory.Build.props</c> it finds; deeper files win. Dropping one
/// next to the generated csproj guarantees any consumer-repo-level
/// properties stop at our boundary.
/// </remarks>
internal static class DirectoryBuildPropsEmitter
{
    private const string Content =
        "<Project>\n"
        + "  <PropertyGroup>\n"
        + "    <!-- Isolate the generated client from properties inherited from the consumer's repo.\n"
        + "         Only opt out of inheritances that would block a standalone build of this csproj. -->\n"
        + "    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n"
        + "  </PropertyGroup>\n"
        + "</Project>\n";

    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        _ = model;
        _ = options;
        return new EmittedFile("Directory.Build.props", Content);
    }
}
