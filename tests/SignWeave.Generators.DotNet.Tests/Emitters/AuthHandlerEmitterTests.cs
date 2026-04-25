using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class AuthHandlerEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model EmptyModel() => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = [],
        Hubs = [],
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
        },
    };

    [Fact]
    public void Emits_File_Under_Auth_Path()
    {
        var file = AuthHandlerEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("Auth/BearerTokenDelegatingHandler.cs", file.RelativePath);
    }

    [Fact]
    public void Emits_DelegatingHandler_With_Bearer_Injection()
    {
        var file = AuthHandlerEmitter.Emit(EmptyModel(), DefaultOptions);

        Assert.Contains("namespace Test.Generated.Auth;", file.Contents);
        Assert.Contains("internal sealed class BearerTokenDelegatingHandler : global::System.Net.Http.DelegatingHandler", file.Contents);
        Assert.Contains("public BearerTokenDelegatingHandler(global::System.Func<global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string?>>? provider)", file.Contents);
        Assert.Contains("if (_provider is not null && request.Headers.Authorization is null)", file.Contents);
        Assert.Contains("request.Headers.Authorization = new global::System.Net.Http.Headers.AuthenticationHeaderValue(\"Bearer\", token);", file.Contents);
    }
}
