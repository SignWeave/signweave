using System.Text.Json;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #83: <c>signweave inspect --explain</c> against the real SampleBackend, with a config that
/// leaves a controller out by a pattern and a type by name: the text and the JSON report say
/// which rule decided, and nothing is written.
/// </summary>
public sealed class InspectAgainstSampleBackendTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "signweave-inspect-test-" + Guid.NewGuid());

    public InspectAgainstSampleBackendTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        { Directory.Delete(_folder, recursive: true); }
        catch { /* best effort */ }
    }

    private async Task<(int Exit, string Out, string Err)> RunAsync(string? filter, bool json)
    {
        var config = Path.Combine(_folder, "signweave.yaml");
        await File.WriteAllTextAsync(config, "targets:\n  - name: web\n    adapter: typescript\n    exclude: [\"SampleBackend.Ping.*\"]\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await InspectCommand.RunAsync(new CliOptions
        {
            Command = "inspect",
            Project = LocateSampleBackendCsproj(),
            Config = config,
            Explain = true,
            ExplainFilter = filter,
            Json = json,
        }, stdout, stderr);
        return (exit, stdout.ToString().Replace("\r\n", "\n", StringComparison.Ordinal), stderr.ToString());
    }

    [Fact]
    public async Task The_Text_Report_Names_The_Rule_And_The_Pattern()
    {
        var (exit, output, error) = await RunAsync("Ping", json: false);

        Assert.True(exit == 0, error);
        Assert.Contains("Target 'web' (typescript): ", output, StringComparison.Ordinal);
        Assert.Contains(
            "  excluded   controller  SampleBackend.Ping.PingController\n"
            + "             The pattern 'SampleBackend.Ping.*' of targets[web].exclude matches it.\n",
            output, StringComparison.Ordinal);
        Assert.DoesNotContain("SampleBackend.Orders", output, StringComparison.Ordinal);
        Assert.Equal(["signweave.yaml"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_Symbol_Nothing_Matches_Says_What_Is_Read()
    {
        var (exit, output, _) = await RunAsync("NoSuchThing", json: false);

        Assert.Equal(0, exit);
        Assert.Contains("0 symbols", output, StringComparison.Ordinal);
        Assert.Contains("No type, controller, action, hub, hub method or event matches 'NoSuchThing'.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Json_Report_Has_Every_Symbol_With_Its_Status_And_Rule()
    {
        var (exit, output, error) = await RunAsync(null, json: true);

        Assert.True(exit == 0, error);
        using var document = JsonDocument.Parse(output);
        var target = Assert.Single(document.RootElement.GetProperty("targets").EnumerateArray());
        Assert.Equal("web", target.GetProperty("target").GetString());
        var symbols = target.GetProperty("symbols").EnumerateArray().ToDictionary(s => s.GetProperty("symbol").GetString()!);

        var ping = symbols["SampleBackend.Ping.PingController"];
        Assert.Equal("excluded", ping.GetProperty("status").GetString());
        Assert.Equal("Config:Exclude", ping.GetProperty("rule").GetString());
        Assert.Equal("SampleBackend.Ping.*", ping.GetProperty("pattern").GetString());

        var orders = symbols["SampleBackend.Orders.OrdersController.Place"];
        Assert.Equal("action", orders.GetProperty("kind").GetString());
        Assert.Equal("generated", orders.GetProperty("status").GetString());
        Assert.Equal("Inherited", orders.GetProperty("rule").GetString());

        Assert.Equal("generated", symbols["SampleBackend.Tracking.OrderTrackingHub"].GetProperty("status").GetString());

        // ADR 0039: how the action's operation is classified, and why.
        var operation = Assert.Single(orders.GetProperty("operations").EnumerateArray());
        Assert.Equal("SampleBackend.Orders.OrdersController", operation.GetProperty("controller").GetString());
        Assert.Equal("POST", operation.GetProperty("method").GetString());
        Assert.Equal("mutation", operation.GetProperty("kind").GetString());
        Assert.Equal("Default", operation.GetProperty("rule").GetString());
        Assert.False(ping.TryGetProperty("operations", out _));
    }

    [Fact]
    public async Task The_Text_Report_Says_Whether_An_Action_Is_A_Query_Or_A_Mutation()
    {
        var (exit, output, error) = await RunAsync("OrdersController.Place", json: false);

        Assert.True(exit == 0, error);
        Assert.Contains(
            "  generated  action      SampleBackend.Orders.OrdersController.Place\n"
            + "             It follows its controller: no attribute and no entry of signweave.yaml decides, and a symbol is included by default.\n"
            + "             mutation (POST): POST is not a safe HTTP method, so the action is a mutation by default.\n",
            output, StringComparison.Ordinal);
    }

    private static string LocateSampleBackendCsproj()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend", "SampleBackend.csproj");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Could not locate samples/SampleBackend/SampleBackend.csproj from " + AppContext.BaseDirectory);
    }
}
