using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// The packages the generated project references, with their versions (#127, ADR 0005,
/// addendum). The defaults float in their line (<c>8.0.*</c>, or <c>9.0.*</c> where the backend
/// needs System.Text.Json 9, <c>[JsonStringEnumMemberName]</c>, ADR 0023), so a consumer gets the
/// patches of that line without a release of SignWeave. <c>packageVersions</c> pins a package;
/// under central package management the project names no versions.
/// </summary>
internal static class PackageReferences
{
    /// <summary>One <c>PackageReference</c>: the package, its version (null under central package management) and the framework it is for.</summary>
    public sealed record Reference(string Id, string? Version, string? Framework);

    private const string NetStandard = "netstandard2.0";
    private const string Net8 = "net8.0";

    public static IReadOnlyList<Reference> Of(Model model, GeneratorOptions options)
    {
        // [JsonStringEnumMemberName] needs System.Text.Json 9 (ADR 0023); net10.0 has it in the box.
        var systemTextJson9 = EnumMemberNames.AnyIn(model);
        string? VersionOf(string id, string line) => options.CentralPackageManagement ? null
            : options.PackageVersions.TryGetValue(id, out var pinned) ? pinned : line;

        var json = systemTextJson9 ? "9.0.*" : "8.0.*";
        var references = new List<Reference>
        {
            new("Microsoft.AspNetCore.SignalR.Client", VersionOf("Microsoft.AspNetCore.SignalR.Client", "8.0.*"), null),
            new("Microsoft.Extensions.Options", VersionOf("Microsoft.Extensions.Options", "8.0.*"), null),
            new("Microsoft.Extensions.DependencyInjection.Abstractions", VersionOf("Microsoft.Extensions.DependencyInjection.Abstractions", "8.0.*"), null),
            new("System.Text.Json", VersionOf("System.Text.Json", json), NetStandard),
            new("Microsoft.Bcl.AsyncInterfaces", VersionOf("Microsoft.Bcl.AsyncInterfaces", json), NetStandard),
        };
        if (systemTextJson9)
            references.Add(new("System.Text.Json", VersionOf("System.Text.Json", json), Net8));
        return references;
    }
}
