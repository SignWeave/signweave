using Microsoft.AspNetCore.SignalR.Client;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #252: SignalR takes a hub method's parameter from the container when its type is registered
/// there, without an attribute, as MVC does for an action (#229). The first tests ask a hosted
/// hub (<see cref="HubBackends.InjectedServices"/>) which parameters a caller passes; the others
/// hold the extractor and the generated .NET client to it.
/// </summary>
public sealed class HubServiceParameterTests
{
    private static async Task<string> Invoke(HubConnection connection, string method, params object?[] arguments)
    {
        try
        {
            return $"{await connection.InvokeCoreAsync(method, typeof(string), arguments)}";
        }
        catch (Microsoft.AspNetCore.SignalR.HubException e)
        {
            return "error: " + e.Message;
        }
    }

    [Fact(Timeout = 30_000)]
    public async Task SignalR_Injects_A_Registered_Service_And_A_Keyed_One_And_The_Caller_Passes_The_Rest()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.InjectedServices(), listen: true);
        await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/tools");

        Assert.Equal("x now", await Invoke(connection, "Run", "x"));
        Assert.Equal("x 1", await Invoke(connection, "Count", "x"));
        Assert.Equal("x keyed", await Invoke(connection, "ByKey", "x"));
        Assert.Equal("x now", await Invoke(connection, "Marked", "x"));
        // A type nothing registers is an argument: no JSON can be an interface, but null can.
        Assert.StartsWith("error: Failed to invoke 'Stray'", await Invoke(connection, "Stray", "x"));
        Assert.StartsWith("error: Failed to invoke 'Stray'", await Invoke(connection, "Stray", "x", new { }));
        Assert.Equal("x", await Invoke(connection, "Stray", "x", null));
        // A CancellationToken is injected into a method that returns a stream (SW3001 for the others).
        var items = new List<string>();
        await foreach (var item in connection.StreamAsyncCore<string>("Ticks", ["x"]))
            items.Add(item);
        Assert.Equal(["x True"], items);
    }

    [Fact(Timeout = 30_000)]
    public async Task With_DisableImplicitFromServicesParameters_Only_FromServices_Injects()
    {
        const string Disabled = "o.DisableImplicitFromServicesParameters = true";
        await using (var backend = await InlineBackend.HostAsync(HubBackends.InjectedServices(Disabled, keyed: false), listen: true))
        {
            await using var connection = await InlineHubClient.ConnectAsync(backend, "/hubs/tools");

            Assert.StartsWith("error: Failed to invoke 'Run'", await Invoke(connection, "Run", "x"));
            Assert.StartsWith("error: Failed to invoke 'Count'", await Invoke(connection, "Count", "x"));
            Assert.Equal("x 1", await Invoke(connection, "Count", "x", new { }));
            Assert.Equal("x now", await Invoke(connection, "Marked", "x"));
        }

        // [FromKeyedServices] needs the container's IServiceProviderIsService, which the switch
        // takes away: SignalR refuses the hub when MapHub runs, so the application does not start.
        var refused = await Record.ExceptionAsync(() => InlineBackend.HostAsync(HubBackends.InjectedServices(Disabled), listen: true));
        Assert.IsType<InvalidOperationException>(refused?.GetBaseException());
        Assert.Contains("FromKeyedServicesAttribute", refused.GetBaseException().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Service_Is_No_Parameter_Of_The_Client_Method()
    {
        var client = InlineHubClient.Generate(HubBackends.InjectedServices());
        var methods = Assert.Single(client.Model.Hubs).ServerMethods.ToDictionary(m => m.Name);

        Assert.Equal(["ByKey", "Count", "Marked", "Run", "Stray"], methods.Keys.Order(StringComparer.Ordinal));
        Assert.All(methods.Values.Where(m => m.Name != "Stray"), m => Assert.Equal(["a"], m.Parameters.Select(p => p.Name)));
        // An interface nothing registers is an argument SignalR reads from the call (#252).
        Assert.Equal(["a", "stray"], methods["Stray"].Parameters.Select(p => p.Name));
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2052");
        Assert.DoesNotContain(client.Model.Types, t => t.Name is "IClock" or "Counter" or "Named");
    }

    [Fact]
    public void With_DisableImplicitFromServicesParameters_A_Registered_Service_Stays_A_Parameter_With_A_Warning()
    {
        var client = InlineHubClient.Generate(HubBackends.InjectedServices("o.DisableImplicitFromServicesParameters = true", keyed: false));
        var methods = Assert.Single(client.Model.Hubs).ServerMethods.ToDictionary(m => m.Name);

        Assert.Equal(["a", "clock"], methods["Run"].Parameters.Select(p => p.Name));
        Assert.Equal(["a", "counter"], methods["Count"].Parameters.Select(p => p.Name));
        Assert.Equal(["a"], methods["Marked"].Parameters.Select(p => p.Name));
        Assert.Equal(["a", "stray"], methods["Stray"].Parameters.Select(p => p.Name));
        Assert.Equal(
            ["ToolsHub.Count", "ToolsHub.Run"],
            client.Diagnostics.Where(d => d.Code == "SW2052").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("HubOptions.DisableImplicitFromServicesParameters is set for ToolsHub, so SignalR does not inject it", client.Diagnostics.First(d => d.Code == "SW2052").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Switch_Of_MVC_Says_Nothing_About_The_Hubs_And_The_Other_Way_Round()
    {
        // ApiBehaviorOptions and HubOptions have a property of one name (#252).
        var source = HubBackends.InjectedServices().Replace(
            "services.AddSingleton<IClock, Clock>();",
            "services.AddSingleton<IClock, Clock>(); services.Configure<ApiBehaviorOptions>(o => o.DisableImplicitFromServicesParameters = true);",
            StringComparison.Ordinal);
        var client = InlineHubClient.Generate(source);

        Assert.Equal(["a"], Assert.Single(client.Model.Hubs).ServerMethods.Single(m => m.Name == "Run").Parameters.Select(p => p.Name));
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Calls_The_Methods_With_The_Arguments_The_Caller_Passes()
    {
        var client = InlineHubClient.Generate(HubBackends.InjectedServices());
        await using var backend = await InlineBackend.HostAsync(HubBackends.InjectedServices(), listen: true);
        await using var facade = client.Connect(backend);
        var tools = InlineHubClient.Hub(facade, "Tools");

        Assert.Equal("x now", (string)await tools.RunAsync("x"));
        Assert.Equal("x 1", (string)await tools.CountAsync("x"));
        Assert.Equal("x keyed", (string)await tools.ByKeyAsync("x"));
        Assert.Equal("x now", (string)await tools.MarkedAsync("x"));
    }

    /// <summary>The switch for all hubs, for <c>ToolsHub</c> only, and whether each hub then injects (<c>true</c>) or takes the clock from the call.</summary>
    public static TheoryData<bool?, bool?, string, bool, bool> Switches => new()
    {
        { null, null, "AddSignalR", true, true },
        { null, true, "AddSignalR", false, true },
        { true, null, "AddSignalR", false, false },
        { true, null, "Configure", false, false },
        // The hub's own options win over those of all hubs, also to turn the injection on again.
        { true, false, "AddSignalR", true, false },
        { true, false, "Configure", true, false },
        { false, true, "AddSignalR", false, true },
    };

    [Theory(Timeout = 30_000)]
    [MemberData(nameof(Switches))]
    public async Task The_Switch_Of_One_Hub_Wins_Over_The_Switch_Of_All_Hubs(bool? global, bool? perHub, string configure, bool toolsInjects, bool otherInjects)
    {
        var source = HubBackends.PerHubSwitch(global, perHub, configure);
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        await using var tools = await InlineHubClient.ConnectAsync(backend, "/hubs/tools");
        await using var other = await InlineHubClient.ConnectAsync(backend, "/hubs/other");

        Assert.Equal(toolsInjects ? "x now" : "error", Short(await Invoke(tools, "Run", "x")));
        Assert.Equal(otherInjects ? "x now" : "error", Short(await Invoke(other, "Run", "x")));

        // The extractor reads the same: a service the hub injects is no parameter of the client method.
        var model = InlineHubClient.Generate(source).Model;
        Assert.Equal(toolsInjects ? ["a"] : ["a", "clock"], model.Hubs.Single(h => h.Name == "Tools").ServerMethods.Single(m => m.Name == "Run").Parameters.Select(p => p.Name));
        Assert.Equal(otherInjects ? ["a"] : ["a", "clock"], model.Hubs.Single(h => h.Name == "Other").ServerMethods.Single(m => m.Name == "Run").Parameters.Select(p => p.Name));

        static string Short(string answer) => answer.StartsWith("error:", StringComparison.Ordinal) ? "error" : answer;
    }

    [Fact]
    public void An_Interface_Nothing_Registers_Stays_A_Parameter_And_The_Doubt_Is_Said_Where_Registrations_Are_Not_Read()
    {
        var client = InlineHubClient.Generate(HubBackends.PerHubSwitch(null, null));
        Assert.Equal(["a", "x"], client.Model.Hubs.Single(h => h.Name == "Tools").ServerMethods.Single(m => m.Name == "Unreg").Parameters.Select(p => p.Name));
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2052");
        // Typed as unknown, as before: the client can pass null.
        Assert.Contains(client.Diagnostics, d => d.Code == "SW4002");

        var scanned = InlineHubClient.Generate(HubBackends.PerHubSwitch(null, null).Replace(
            "services.AddSingleton<IClock, Clock>();", "services.AddSingleton<IClock, Clock>(); var t = typeof(Clock); services.AddSingleton(t);", StringComparison.Ordinal));
        Assert.Equal(["a", "x"], scanned.Model.Hubs.Single(h => h.Name == "Tools").ServerMethods.Single(m => m.Name == "Unreg").Parameters.Select(p => p.Name));
        Assert.Contains(scanned.Diagnostics, d => d.Code == "SW2052" && d.Subject == "ToolsHub.Unreg");
    }
}
