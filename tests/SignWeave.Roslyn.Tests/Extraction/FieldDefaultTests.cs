using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #223: the model says which constant the source gives a member where a payload has no key for
/// it, for a positional parameter and for a property's initializer; a default that is computed
/// is none.
/// </summary>
public sealed class FieldDefaultTests
{
    private static RecordType Extract(string type)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;

            public enum Kind { Report, Photo }
            {{type}}

            [ApiController, Route("t")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpPost] public ActionResult<Thing> Send(Thing thing) => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "dotnet",
        }).Model;
        return Assert.IsType<RecordType>(model.Types.Single(t => t.Name == "Thing"));
    }

    private static FieldShape Field(RecordType record, string name) => record.Fields.Single(f => f.Name == name);

    [Fact]
    public void The_Default_Of_A_Positional_Parameter_Is_A_Constant()
    {
        var thing = Extract("public sealed record Thing(int Id, string? Text = null, int Page = 1, Kind Kind = Kind.Photo, Guid Owner = default);");

        Assert.Null(Field(thing, "Id").DefaultValue);
        Assert.Null(Field(thing, "Text").DefaultValue);
        Assert.Equal(1, Field(thing, "Page").DefaultValue);
        Assert.Equal(1, Field(thing, "Kind").DefaultValue);
        Assert.Null(Field(thing, "Owner").DefaultValue);
    }

    [Fact]
    public void A_Constant_Initializer_Of_A_Property_Is_Read()
    {
        var thing = Extract("""
            public sealed class Thing
            {
                private const int Standard = 20;
                public string Title { get; set; } = "";
                public string Label { get; set; } = string.Empty;
                public int Size { get; set; } = Standard + 5;
                public bool Open { get; set; } = true;
                public Kind Kind { get; set; } = Kind.Photo;
                public string? Note { get; set; } = null;
                public string Late { get; set; } = null!;
                public int Zero { get; set; } = default;
                public int None { get; set; }
            }
            """);

        Assert.Equal("", Field(thing, "Title").DefaultValue);
        Assert.Equal("", Field(thing, "Label").DefaultValue);
        Assert.Equal(25, Field(thing, "Size").DefaultValue);
        Assert.Equal(true, Field(thing, "Open").DefaultValue);
        Assert.Equal(1, Field(thing, "Kind").DefaultValue);
        Assert.Null(Field(thing, "Note").DefaultValue);
        Assert.Null(Field(thing, "Late").DefaultValue);
        Assert.Null(Field(thing, "Zero").DefaultValue);
        Assert.Null(Field(thing, "None").DefaultValue);
    }

    [Fact]
    public void An_Initializer_That_Is_No_Constant_Gives_No_Default_Value()
    {
        var thing = Extract("""
            public sealed class Thing
            {
                public Thing() => Made = "constructor";
                public List<string> Tags { get; set; } = [];
                public Dictionary<string, int> Counts { get; set; } = new();
                public DateTime At { get; set; } = DateTime.UtcNow;
                public Guid Id { get; set; } = Guid.NewGuid();
                public string Name { get; set; } = Environment.MachineName;
                public string? Made { get; set; }
            }
            """);

        Assert.All(thing.Fields, f => Assert.Null(f.DefaultValue));
        // A request may still leave such a member out; the server then computes it.
        Assert.All(thing.Fields, f => Assert.False(f.IsRequired, f.Name));
    }
}
