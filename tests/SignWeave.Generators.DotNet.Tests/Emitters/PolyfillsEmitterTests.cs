using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class PolyfillsEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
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
    public void Emits_Polyfills_File_At_Internal_Path()
    {
        var file = PolyfillsEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("Internal/Polyfills.cs", file.RelativePath);
    }

    [Fact]
    public void Wraps_IsExternalInit_In_NetStandard_Block()
    {
        var file = PolyfillsEmitter.Emit(EmptyModel(), DefaultOptions);

        Assert.Contains("#if NETSTANDARD2_0", file.Contents);
        Assert.Contains("namespace System.Runtime.CompilerServices", file.Contents);
        Assert.Contains("internal static class IsExternalInit", file.Contents);
        Assert.Contains("#endif", file.Contents);

        // Order: #if before namespace before #endif.
        var ifIdx = file.Contents.IndexOf("#if NETSTANDARD2_0", StringComparison.Ordinal);
        var nsIdx = file.Contents.IndexOf("namespace System.Runtime.CompilerServices", StringComparison.Ordinal);
        var endifIdx = file.Contents.IndexOf("#endif", StringComparison.Ordinal);
        Assert.True(ifIdx < nsIdx && nsIdx < endifIdx);
    }
}
