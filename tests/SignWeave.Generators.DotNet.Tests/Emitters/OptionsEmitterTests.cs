using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class OptionsEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model BuildModel(params HubContract[] hubs) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "SampleBackend" },
        Types = [],
        Hubs = hubs,
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    private static HubContract Hub(string name) => new()
    {
        Name = name,
        RoutePath = $"/hubs/{name.ToLowerInvariant()}",
        ServerMethods = [],
        ReceiverMethods = [],
        Filter = FilterMetadata.Empty,
    };

    [Fact]
    public void Emits_File_At_Options_Path_Named_From_SourceProjectName()
    {
        var file = OptionsEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Equal("Options/SampleBackendClientOptions.cs", file.RelativePath);
    }

    [Fact]
    public void Emits_Options_Class_With_Required_Fields()
    {
        var file = OptionsEmitter.Emit(BuildModel(), DefaultOptions);

        Assert.Contains("public sealed class SampleBackendClientOptions", file.Contents);
        Assert.Contains("public global::System.Uri BaseAddress { get; set; }", file.Contents);
        Assert.Contains("public global::System.Func<global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string?>>? AccessTokenProvider { get; set; }", file.Contents);
        Assert.Contains("public global::System.Action<global::System.Text.Json.JsonSerializerOptions>? ConfigureJson { get; set; }", file.Contents);
        Assert.Contains("public global::System.Action<global::System.Net.Http.HttpClient>? ConfigureHttpClient { get; set; }", file.Contents);
        Assert.Contains("public global::System.Action<global::Microsoft.AspNetCore.SignalR.Client.IHubConnectionBuilder>? ConfigureAllHubs { get; set; }", file.Contents);
    }

    [Fact]
    public void Emits_Per_Hub_Options_Property_For_Each_Hub()
    {
        var file = OptionsEmitter.Emit(BuildModel(Hub("OrderTracking"), Hub("Notifications")), DefaultOptions);

        Assert.Contains("public HubClientOptions OrderTrackingHub { get; } = new();", file.Contents);
        Assert.Contains("public HubClientOptions NotificationsHub { get; } = new();", file.Contents);
    }

    [Fact]
    public void Emits_HubClientOptions_Helper_Class_Once()
    {
        var file = OptionsEmitter.Emit(BuildModel(Hub("A"), Hub("B")), DefaultOptions);

        var occurrences = System.Text.RegularExpressions.Regex.Matches(file.Contents, "public sealed class HubClientOptions").Count;
        Assert.Equal(1, occurrences);
        Assert.Contains("public bool AutoReconnect { get; set; } = true;", file.Contents);
        // #79: the hub's URL, in place of the one that was read.
        Assert.Contains("public string? Path { get; set; }", file.Contents);
        Assert.Contains("public global::System.Uri? Url { get; set; }", file.Contents);
        Assert.Contains("public global::System.Action<global::Microsoft.AspNetCore.SignalR.Client.IHubConnectionBuilder>? Configure { get; set; }", file.Contents);
    }

    [Fact]
    public void Dotted_SourceProjectName_Is_Sanitized_Into_A_Valid_CSharp_Identifier()
    {
        var model = BuildModel() with { Header = BuildModel().Header with { SourceProjectName = "MyCompany.Core" } };

        var file = OptionsEmitter.Emit(model, DefaultOptions);

        Assert.Equal("Options/MyCompanyCoreClientOptions.cs", file.RelativePath);
        Assert.Contains("public sealed class MyCompanyCoreClientOptions", file.Contents);
        Assert.DoesNotContain("MyCompany.Core", file.Contents);
    }

    [Fact]
    public void ClientName_Option_Replaces_The_SourceProjectName_Prefix()
    {
        var model = BuildModel() with { Header = BuildModel().Header with { SourceProjectName = "ShopBackend" } };

        var file = OptionsEmitter.Emit(model, DefaultOptions with { ClientName = "Contoso" });

        Assert.Equal("Options/ContosoClientOptions.cs", file.RelativePath);
        Assert.Contains("public sealed class ContosoClientOptions", file.Contents);
        Assert.DoesNotContain("ShopBackend", file.Contents);
    }
}
