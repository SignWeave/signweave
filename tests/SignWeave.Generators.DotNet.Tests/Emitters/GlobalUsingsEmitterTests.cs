using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class GlobalUsingsEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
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
    public void Emits_File_At_Internal_Path()
    {
        var file = GlobalUsingsEmitter.Emit(EmptyModel(), DefaultOptions);
        Assert.Equal("Internal/GlobalUsings.cs", file.RelativePath);
    }

    [Fact]
    public void Aliases_DateOnly_To_DateTime_On_NetStandard20()
    {
        var file = GlobalUsingsEmitter.Emit(EmptyModel(), DefaultOptions);
        var ns20Section = ExtractBranch(file.Contents, "#if NETSTANDARD2_0", "#else");

        Assert.Contains("global using DateOnly = global::System.DateTime;", ns20Section);
        Assert.Contains("global using TimeOnly = global::System.TimeSpan;", ns20Section);
    }

    [Fact]
    public void Preserves_DateOnly_And_TimeOnly_On_Net80_And_Later()
    {
        var file = GlobalUsingsEmitter.Emit(EmptyModel(), DefaultOptions);
        var modernSection = ExtractBranch(file.Contents, "#else", "#endif");

        Assert.Contains("global using DateOnly = global::System.DateOnly;", modernSection);
        Assert.Contains("global using TimeOnly = global::System.TimeOnly;", modernSection);
    }

    private static string ExtractBranch(string contents, string startMarker, string endMarker)
    {
        var startIdx = contents.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(startIdx >= 0, $"missing '{startMarker}' in file contents");

        var endIdx = contents.IndexOf(endMarker, startIdx + startMarker.Length, StringComparison.Ordinal);
        Assert.True(endIdx >= 0, $"missing '{endMarker}' after '{startMarker}'");

        return contents[(startIdx + startMarker.Length)..endIdx];
    }
}
