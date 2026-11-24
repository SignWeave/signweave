using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #171: System.Text.Json writes a <c>ReadOnlyMemory&lt;byte&gt;</c> and a <c>Memory&lt;byte&gt;</c>
/// like a <c>byte[]</c>, but model binding has no binder for them
/// (<c>BytesPremiseTests.Model_Binding_Has_No_Binder_For_A_Memory_Type</c>): an action that reads
/// one from the route, the query or a form fails whatever is sent. That is said, not passed over.
/// </summary>
public sealed class MemoryParameterTests
{
    private static ExtractionResult Extract(string actions, string types = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;

            {{types}}

            [ApiController, Route("m")]
            public sealed class MemoryController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    [Theory]
    [InlineData("[HttpGet] public ActionResult<int> Read([FromQuery] ReadOnlyMemory<byte> data) => default!;", "the query")]
    [InlineData("[HttpGet] public ActionResult<int> Read([FromQuery] Memory<byte>? data = null) => default!;", "the query")]
    [InlineData("[HttpGet(\"{data}\")] public ActionResult<int> Read([FromRoute] ReadOnlyMemory<byte> data) => default!;", "the route")]
    [InlineData("[HttpPost] public ActionResult<int> Read([FromForm] Memory<byte> data) => default!;", "a form")]
    public void A_Memory_Type_Read_From_A_Url_Or_A_Form_Is_Reported(string action, string source)
    {
        var warning = Assert.Single(Extract(action).Diagnostics, d => d.Descriptor == DiagnosticCatalog.MemoryTypeNotBound);

        Assert.Equal("SW2020", warning.Descriptor.Code);
        Assert.Equal("Memory.Read", warning.Subject);
        Assert.Contains("'data'", warning.Message);
        Assert.Contains(source, warning.Message);
        Assert.Contains("byte[]", warning.Message);
    }

    [Fact]
    public void A_Memory_Type_In_A_Json_Body_And_A_Byte_Array_Anywhere_Are_Not_Reported()
    {
        var result = Extract("""
            [HttpPost] public ActionResult<ReadOnlyMemory<byte>> Echo([FromBody] ReadOnlyMemory<byte> data) => default!;
            [HttpGet("q")] public ActionResult<int> Query([FromQuery] byte[] data) => default!;
            [HttpPost("f")] public ActionResult<int> Form([FromForm] byte[] data) => default!;
            """);

        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor.Code.StartsWith("SW2", StringComparison.Ordinal));
        Assert.Equal(PrimitiveKind.Bytes, Assert.IsType<PrimitiveRef>(result.Model.Rest.Single().Operations.Single(o => o.Name == "Echo").Body!.Type).Kind);
    }

    [Fact]
    public void A_Memory_Member_Of_A_Query_Object_Is_Left_Out_And_Reported()
    {
        var result = Extract(
            "[HttpGet] public ActionResult<int> Find([FromQuery] Search search) => default!;",
            "public sealed class Search { public ReadOnlyMemory<byte> Hash { get; set; } public byte[]? Data { get; set; } }");

        var warning = Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.QueryMemberOmitted);
        Assert.Contains("Hash", warning.Message);
        Assert.Contains("byte[]", warning.Message);
        var members = result.Model.Rest.Single().Operations.Single().Parameters.Single().QueryMembers!;
        Assert.Equal(["Data"], members.Select(m => m.Field));
    }
}
