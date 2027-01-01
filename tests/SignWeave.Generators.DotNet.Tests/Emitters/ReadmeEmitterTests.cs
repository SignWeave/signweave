using System.Text.RegularExpressions;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>The README of a generated client describes that client: its names, its options, its files.</summary>
public sealed class ReadmeEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static readonly TypeRef Number = new PrimitiveRef(PrimitiveKind.Int32);

    private static RestOperation Operation(string name, bool streams = false, TypeRef? body = null) => new()
    {
        Name = name,
        Method = RestMethod.Get,
        Path = name,
        Parameters = [],
        Responses = [new RestResponse { StatusCode = 200, Type = body ?? Number }],
        IsStreaming = streams,
        Filter = FilterMetadata.Empty,
    };

    /// <summary>200 with a body and 204 without: such a result has no <c>EnsureSuccess()</c>.</summary>
    private static RestOperation WithTwoSuccesses(string name)
        => Operation(name) with { Responses = [new RestResponse { StatusCode = 200, Type = Number }, new RestResponse { StatusCode = 204 }] };

    private static RestResource Controller(string name, params RestOperation[] operations) => new()
    {
        Name = name,
        RoutePrefix = name,
        Operations = operations,
        Filter = FilterMetadata.Empty,
    };

    private static HubContract Hub(string name) => new()
    {
        Name = name,
        RoutePath = "/hubs/" + name,
        ServerMethods = [],
        ReceiverMethods = [],
        Filter = FilterMetadata.Empty,
    };

    private static Model ModelOf(IReadOnlyList<RestResource> rest, IReadOnlyList<HubContract> hubs) => new()
    {
        Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "SampleBackend" },
        Types = [],
        Hubs = hubs,
        Rest = rest,
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    private static string Readme(IReadOnlyList<RestResource> rest, IReadOnlyList<HubContract> hubs)
        => ReadmeEmitter.Emit(ModelOf(rest, hubs), DefaultOptions).Contents;

    [Fact]
    public void A_Controller_And_A_Hub_Are_Listed_As_The_Facade_Names_Them()
    {
        // The façade has ToString_ for a controller or a hub called ToString, and @class for one called class (#287).
        var readme = Readme([Controller("ToString", Operation("Get")), Controller("class", Operation("Get"))], [Hub("ToString")]);

        Assert.Contains("`Rest.ToString_`, `Rest.@class`", readme);
        Assert.Contains("`Hubs.ToString_`", readme);
        Assert.DoesNotContain("`Rest.ToString`", readme);
        Assert.DoesNotContain("`Hubs.ToString`", readme);
        // The options keep the hub's own name.
        Assert.Contains("| `ToStringHub.Path` | The path of `Hubs.ToString_` behind `BaseAddress`", readme);
    }

    [Fact]
    public void The_Example_Call_Is_A_Method_Of_This_Client()
    {
        // A GET with a body of a declared type: a stream has no …Async method, and a download is a poor example of a value.
        var readme = Readme(
            [Controller("Feed", Operation("Events", streams: true)), Controller("Reports", Operation("Download", body: new BinaryRef())), Controller("Orders", Operation("List"), Operation("Get"))],
            []);

        Assert.Contains("`await client.Rest.Orders.ListAsync(…).EnsureSuccess()`", readme);
        Assert.DoesNotContain("Rest.Items", readme);
    }

    [Fact]
    public void The_Example_Call_Falls_Back_To_Any_Method_Whose_Result_Has_EnsureSuccess()
    {
        var readme = Readme([Controller("Reports", Operation("Download", body: new BinaryRef()))], []);

        Assert.Contains("`await client.Rest.Reports.DownloadAsync(…).EnsureSuccess()`", readme);
    }

    [Fact]
    public void The_Example_Call_Is_Not_A_Method_Whose_Result_Has_No_EnsureSuccess()
    {
        // 200 with a body and 204: the result has no EnsureSuccess(), so the call would not compile.
        var readme = Readme([Controller("Orders", WithTwoSuccesses("Find"), Operation("Get"))], []);

        Assert.Contains("`await client.Rest.Orders.GetAsync(…).EnsureSuccess()`", readme);
        Assert.DoesNotContain("FindAsync", readme);
    }

    [Fact]
    public void The_Example_Call_Is_Not_An_Obsolete_Method_Where_Another_Will_Do()
    {
        var readme = Readme([Controller("Orders", Operation("Old") with { Obsolete = new Obsolescence() }, Operation("Get"))], []);

        Assert.Contains("`await client.Rest.Orders.GetAsync(…).EnsureSuccess()`", readme);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_Client_Without_EnsureSuccess_Is_Not_Told_Of_It(bool streams)
    {
        // Every operation streams, or none has a result with EnsureSuccess(): ApiResultExtensions is not generated.
        var model = ModelOf([Controller("Feed", streams ? Operation("Events", streams: true) : WithTwoSuccesses("Find"))], []);
        Assert.DoesNotContain("ApiResultExtensions", ApiResultEmitter.Emit(model, DefaultOptions).Contents);

        var readme = ReadmeEmitter.Emit(model, DefaultOptions).Contents;

        Assert.DoesNotContain("EnsureSuccess", readme);
        Assert.Contains("`ApiResult` and `ApiException` with its `ApiProblem`.", readme);
    }

    [Fact]
    public void The_File_Types_Are_Named_Where_The_Client_Has_Them()
    {
        var plain = Readme([Controller("Orders", Operation("Get"))], []);
        Assert.DoesNotContain("FileResponse", plain);
        Assert.DoesNotContain("FileUpload", plain);

        var download = Readme([Controller("Reports", Operation("Get", body: new BinaryRef()))], []);
        Assert.Contains("`FileResponse`, for a download, and for a body the backend does not declare that is neither JSON nor text", download);
        Assert.DoesNotContain("FileUpload", download);

        var upload = Readme([Controller("Files", Operation("Put") with { Form = new RestForm() })], []);
        Assert.Contains("`FileUpload`, for a file of a form", upload);
        Assert.DoesNotContain("FileResponse", upload);
    }

    [Fact]
    public void Every_Option_Of_The_Client_Has_A_Row()
    {
        var model = ModelOf([Controller("Orders", Operation("Get"))], [Hub("Chat")]);
        var readme = ReadmeEmitter.Emit(model, DefaultOptions).Contents;

        // The options as the client declares them, so that a new one is not forgotten here.
        var declared = Regex.Matches(OptionsEmitter.Emit(model, DefaultOptions).Contents, @"public [^\n(]*? (\w+) \{ get;")
            .Select(m => m.Groups[1].Value)
            .ToList();
        Assert.Contains("HttpMessageHandler", declared);
        Assert.Contains("ChatHub", declared);
        Assert.Contains("AutoReconnect", declared);

        // What is declared after ChatHub is an option of a hub.
        foreach (var option in declared.Where(name => name != "ChatHub"))
        {
            var row = declared.IndexOf(option) > declared.IndexOf("ChatHub") ? $"| `ChatHub.{option}` |" : $"| `{option}` |";
            Assert.Contains(row, readme);
        }

        Assert.Contains("| `BaseAddress` | The backend's address. Required, unless the `HttpClient` of the options has one; both set and different is an `ArgumentException`. |", readme);
    }

    [Fact]
    public void A_Client_With_Hubs_Only_Has_The_Handler_Options_And_Not_The_Rest_Ones()
    {
        var readme = Readme([], [Hub("Chat")]);

        Assert.Contains("| `HttpMessageHandler` |", readme);
        Assert.Contains("It is asked by every hub connection whenever it connects", readme);
        // The HttpClient of the options is for the REST clients: without them the README does not point to it.
        Assert.Contains("| `BaseAddress` | The backend's address. Required. |", readme);
        Assert.DoesNotContain("| `ConfigureHttpClient` |", readme);
        Assert.DoesNotContain("| `HttpClient` |", readme);
        // ConfigureJson is for the REST clients too: the converter goes to the hubs' protocol.
        Assert.DoesNotContain("ConfigureJson", readme);
        Assert.Contains("that writes date-only strings to the hubs' JSON protocol in `ConfigureAllHubs`", readme);
    }

    [Fact]
    public void A_Client_With_Rest_Only_Says_Nothing_Of_Hubs()
    {
        var readme = Readme([Controller("Orders", Operation("Get"))], []);

        Assert.Contains("It is asked when the REST clients are first used (not with an `HttpClient` of the options). Return a new handler", readme);
        Assert.Contains("that writes date-only strings in `ConfigureJson`, or target", readme);
        Assert.DoesNotContain("hub", readme, StringComparison.OrdinalIgnoreCase);
    }
}
