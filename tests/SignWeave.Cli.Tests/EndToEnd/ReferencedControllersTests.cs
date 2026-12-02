using System.Net;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ReferencedControllers.Backend;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #259, against the real projects of <c>tests/Fixtures/ReferencedControllers</c>: first what
/// ASP.NET Core serves, hosted from its own build output (deps.json and all); then what the CLI
/// generates for it. By default the application parts are the entry assembly and the referenced
/// assemblies that reference MVC, so a controller of a class library on the shared framework is
/// served; <c>ConfigureApplicationPartManager</c> can take a part out again, which the generator
/// does not read and says so (SW2033).
/// </summary>
public sealed class ReferencedControllersTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "signweave-referenced-controllers-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_folder, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task AspNetCore_Serves_The_Controllers_Of_Referenced_Libraries_That_Reference_Mvc()
    {
        await using var factory = new WebApplicationFactory<OwnController>();
        using var http = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/own")).StatusCode);
        Assert.Equal("{\"id\":1,\"name\":\"from the library\"}", await http.GetStringAsync("/library/items"));
        // Taken out of the parts by ConfigureApplicationPartManager.
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/hidden/items")).StatusCode);

        var parts = factory.Services.GetRequiredService<ApplicationPartManager>().ApplicationParts.Select(p => p.Name).ToList();
        Assert.Contains("ReferencedControllers.Backend", parts);
        Assert.Contains("ReferencedControllers.Library", parts);
        Assert.DoesNotContain("ReferencedControllers.Hidden", parts);
    }

    [Fact]
    public async Task The_Cli_Generates_The_Controllers_Of_Referenced_Projects_And_Says_That_Parts_Changed_In_Code_Are_Not_Read()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(new CliOptions { Project = LocateBackend(), Target = "typescript", Out = _folder }, stdout, stderr);

        Assert.True(exit == 0, stderr.ToString());
        var client = await File.ReadAllTextAsync(Path.Combine(_folder, "rest-client.ts"));
        Assert.Contains("export function createLibraryItemsClient(adapter: HttpAdapter): LibraryItemsClientWithUrls {", client, StringComparison.Ordinal);
        Assert.Contains("export function createOwnClient(adapter: HttpAdapter): OwnClientWithUrls {", client, StringComparison.Ordinal);
        // Not served, and generated: ConfigureApplicationPartManager is not read.
        Assert.Contains("export function createHiddenItemsClient(", client, StringComparison.Ordinal);
        Assert.Contains("export interface LibraryItem {", await File.ReadAllTextAsync(Path.Combine(_folder, "schema.ts")), StringComparison.Ordinal);
        // Once per referenced project.
        Assert.Contains("warning SW2033: ReferencedControllers.Hidden:", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("warning SW2033: ReferencedControllers.Library:", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Exclude_Of_A_Target_Leaves_Out_A_Part_The_Backend_Removes()
    {
        Directory.CreateDirectory(_folder);
        var config = Path.Combine(_folder, "signweave.yaml");
        await File.WriteAllTextAsync(config, "targets:\n  - name: typescript\n    exclude: [\"ReferencedControllers.Hidden.**\"]\n");
        var output = Path.Combine(_folder, "out");
        var stderr = new StringWriter();

        var exit = await GenerateCommand.RunAsync(new CliOptions { Project = LocateBackend(), Target = "typescript", Out = output, Config = config }, new StringWriter(), stderr);

        Assert.True(exit == 0, stderr.ToString());
        var client = await File.ReadAllTextAsync(Path.Combine(output, "rest-client.ts"));
        Assert.DoesNotContain("HiddenItems", client, StringComparison.Ordinal);
        Assert.Contains("createLibraryItemsClient", client, StringComparison.Ordinal);
        Assert.DoesNotContain("SW2033: ReferencedControllers.Hidden:", stderr.ToString(), StringComparison.Ordinal);
    }

    private static string LocateBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "Fixtures", "ReferencedControllers", "Backend", "ReferencedControllers.Backend.csproj");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Could not locate the ReferencedControllers backend from " + AppContext.BaseDirectory);
    }
}
