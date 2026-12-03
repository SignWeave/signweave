using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #293, ADR 0042: the fields the serializer writes and reads are fields of the model. A field
/// with <c>[JsonInclude]</c> is, of any accessibility; a public field is where the options have
/// <c>IncludeFields = true</c>; a non-public property with <c>[JsonInclude]</c> is. A static field
/// and a constant never are. A <c>readonly</c> field is written and not read.
/// </summary>
public sealed class JsonFieldExtractionTests
{
    private static ExtractionResult Extract(string options)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed class Point
            {
                public int X;
                public int? Maybe;
                [JsonInclude] private int _secret = 7;
                public readonly int Fixed = 3;
                [JsonInclude, JsonPropertyName("n")] internal string Note = "n";
                [JsonIgnore] public int Hidden;
                public static int Static;
                public const int Constant = 1;
                [JsonInclude] private string Code { get; set; } = "c";
                private string NotIncluded { get; set; } = "";
                public int Prop { get; set; }
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services, bool flag)
                    => services.AddControllers().AddJsonOptions(o => { {{options}} });
            }

            [ApiController, Route("points")]
            public sealed class PointsController : ControllerBase
            {
                [HttpGet] public ActionResult<Point> Get() => default!;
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

    private static string[] Fields(ExtractionResult result)
        => result.Model.Types.OfType<RecordType>().Single(t => t.Name == "Point").Fields
            .Select(f => $"{f.WireName ?? f.Name}{(f.IsReadByServer ? " read" : "")}{(f.IsWrittenByServer ? " written" : "")}{(f.IsNullable ? " nullable" : "")}{(f.IsRequired ? " required" : "")}")
            .ToArray();

    [Fact]
    public void Without_IncludeFields_Only_The_Fields_With_JsonInclude_Are_On_The_Wire()
    {
        Assert.Equal(
            ["_secret read written", "n read written", "Code read written", "Prop read written required"],
            Fields(Extract("")));
    }

    [Fact]
    public void With_IncludeFields_Every_Public_Field_Is_On_The_Wire()
    {
        Assert.Equal(
            ["X read written required", "Maybe read written nullable", "_secret read written", "Fixed written", "n read written", "Code read written", "Prop read written required"],
            Fields(Extract("o.JsonSerializerOptions.IncludeFields = true;")));
    }

    // Model binding sets public properties only (measured in the .NET generator's
    // JsonFieldRoundTripTests): every other member on the wire is the serializer's alone.
    [Fact]
    public void A_Field_And_A_Non_Public_Property_Are_Serializer_Only()
    {
        Assert.Equal(
            ["X", "Maybe", "_secret", "Fixed", "n", "Code"],
            Extract("o.JsonSerializerOptions.IncludeFields = true;").Model.Types.OfType<RecordType>().Single(t => t.Name == "Point").Fields
                .Where(f => f.IsSerializerOnly).Select(f => f.WireName ?? f.Name));
    }

    // A record that is a query object and a JSON body: the query never sends what only the
    // serializer reads, the body does (#293).
    [Fact]
    public void A_Query_Object_That_Is_Also_A_Body_Does_Not_Send_The_Serializer_Only_Members()
    {
        var compilation = CompilationFixture.Build("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed class Both
            {
                public int Page { get; set; }
                public int Field;
                [JsonInclude] private int Hidden { get; set; }
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
            }

            [ApiController, Route("both")]
            public sealed class BothController : ControllerBase
            {
                [HttpGet] public ActionResult Query([FromQuery] Both both) => default!;
                [HttpPost] public ActionResult Post(Both both) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model;
        var both = model.Types.OfType<RecordType>().Single(t => t.Name == "Both");

        // The body reads every member, so the request shape has them all.
        Assert.Equal(["Page", "Field", "Hidden"], both.Fields.Where(f => f.IsReadByServer).Select(f => f.Name));
        Assert.Contains(both.Id.Value, TypeShapes.BoundMemberByMember(model));
        Assert.DoesNotContain(both.Id.Value, TypeShapes.BoundOnly(model));
        Assert.Equal(["Field", "Hidden"], TypeShapes.For(model).NotBound(both.Id).Select(f => f.Name));
    }

    // A demanded field and a base's field (#293): the .NET client makes them init properties of a
    // record that is a query object, and says so where the body needs one.
    [Fact]
    public void A_Demanded_Field_And_A_Base_Field_Are_Serializer_Only_And_Found_Through_The_Derived_Record()
    {
        var compilation = CompilationFixture.Build("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public class BaseQuery { public int Page { get; set; } public int BaseField; }
            public sealed class DerivedQuery : BaseQuery
            {
                public int Extra { get; set; }
                [JsonRequired] public int Needed;
                public required int Demanded;
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IncludeFields = true);
            }

            [ApiController, Route("q")]
            public sealed class QController : ControllerBase
            {
                [HttpGet] public ActionResult Query([FromQuery] DerivedQuery query) => default!;
                [HttpPost] public ActionResult Post(DerivedQuery query) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "dotnet",
        }).Model;
        var derived = model.Types.OfType<RecordType>().Single(t => t.Name == "DerivedQuery");
        var shapes = TypeShapes.For(model);

        Assert.Equal(
            ["Needed required", "Demanded required"],
            derived.Fields.Where(f => f.IsSerializerOnly).Select(f => $"{f.Name}{(f.IsExplicitlyRequired ? " required" : "")}"));
        // The base's field is left out of the query as well.
        Assert.Equal(["BaseField", "Demanded", "Needed"], shapes.NotBound(derived.Id).Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal("BaseField", shapes.Field(derived.Id, "BaseField")?.Name);
        Assert.Null(shapes.Field(derived.Id, "Missing"));
    }

    // A record has one set of members in every client, the .NET one too: a member only one side
    // has on the wire is lost on the other, so the hub member is left out for every target.
    [Theory]
    [InlineData("typescript", "o.JsonSerializerOptions.IncludeFields = true", "", "'x' is on the wire for REST and not for hubs")]
    [InlineData("dotnet", "o.JsonSerializerOptions.IncludeFields = true", "", "'x' is on the wire for REST and not for hubs")]
    [InlineData("typescript", "o.JsonSerializerOptions.IncludeFields = true", "o.PayloadSerializerOptions.IncludeFields = true; o.PayloadSerializerOptions.IgnoreReadOnlyFields = true", "'z' is on the wire for REST and not for hubs")]
    [InlineData("dotnet", "", "o.PayloadSerializerOptions.IgnoreReadOnlyProperties = true", "'sum' is on the wire for REST and not for hubs")]
    public void A_Type_Whose_Members_Only_One_Side_Writes_Is_Reported_Where_A_Hub_Reaches_It(string target, string rest, string hubs, string difference)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed class Pos { public int X; public readonly int Z = 3; public int Y { get; set; } public int Sum => X + Y; }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    services.AddControllers().AddJsonOptions(o => { {{rest}}; });
                    services.AddSignalR().AddJsonProtocol(o => { {{hubs}}; });
                }
            }

            [ApiController, Route("pos")]
            public sealed class PosController : ControllerBase
            {
                [HttpGet] public ActionResult<Pos> Get() => default!;
            }

            public sealed class PosHub : Hub
            {
                public Pos Echo(Pos pos) => pos;
            }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });

        var reported = Assert.Single(result.Diagnostics, d => d.Code == "SW3022");
        Assert.Equal("PosHub.Echo", reported.Subject);
        Assert.Contains(difference, reported.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Model.Hubs.SelectMany(h => h.ServerMethods), m => m.Name == "Echo");
    }

    [Fact]
    public void IgnoreReadOnlyFields_Leaves_A_Readonly_Field_Out_Of_What_The_Server_Writes()
    {
        // Measured: also a readonly field with [JsonInclude]. A field neither written nor read is
        // no field of the model.
        Assert.Equal(
            ["X read written required", "Maybe read written nullable", "_secret read written", "n read written", "Code read written", "Prop read written required"],
            Fields(Extract("o.JsonSerializerOptions.IncludeFields = true; o.JsonSerializerOptions.IgnoreReadOnlyFields = true;")));
    }

    [Fact]
    public void IgnoreReadOnlyProperties_Leaves_A_Property_Without_A_Setter_Out_Unless_It_Is_A_Collection()
    {
        var compilation = CompilationFixture.Build("""
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            public sealed class Totals
            {
                public Totals(int bound) { Bound = bound; }
                public int Bound { get; }
                public int Computed => 1;
                public int Init { get; init; }
                [JsonInclude] public int PrivateSet { get; private set; }
                public int NotIncluded { get; private set; }
                public List<int> Items { get; } = [];
                public int[] Array { get; } = [];
                public Dictionary<string, int> Map { get; } = new();
                public string Text => "";
            }

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.IgnoreReadOnlyProperties = true);
            }

            [ApiController, Route("totals")]
            public sealed class TotalsController : ControllerBase
            {
                [HttpGet] public ActionResult<Totals> Get() => default!;
                [HttpPost] public ActionResult Post(Totals totals) => default!;
            }
            """);
        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        // The constructor still binds Bound: it is read and not written.
        Assert.Equal(
            ["Bound read", "Init read written", "PrivateSet read written", "Items written", "Array written", "Map written"],
            result.Model.Types.OfType<RecordType>().Single(t => t.Name == "Totals").Fields
                .Select(f => $"{f.Name}{(f.IsReadByServer ? " read" : "")}{(f.IsWrittenByServer ? " written" : "")}"));
    }

    [Theory]
    [InlineData("IgnoreReadOnlyFields")]
    [InlineData("IgnoreReadOnlyProperties")]
    public void A_Read_Only_Setting_That_Is_No_Constant_Is_Reported(string setting)
    {
        var result = Extract($"o.JsonSerializerOptions.{setting} = flag;");

        Assert.Equal(["_secret read written", "n read written", "Code read written", "Prop read written required"], Fields(result));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW1004" && d.Message.Contains(setting, StringComparison.Ordinal));
    }

    [Fact]
    public void An_IncludeFields_That_Is_No_Constant_Is_Reported()
    {
        var result = Extract("o.JsonSerializerOptions.IncludeFields = flag;");

        Assert.Equal(["_secret read written", "n read written", "Code read written", "Prop read written required"], Fields(result));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW1004" && d.Message.Contains("IncludeFields", StringComparison.Ordinal));
    }
}
