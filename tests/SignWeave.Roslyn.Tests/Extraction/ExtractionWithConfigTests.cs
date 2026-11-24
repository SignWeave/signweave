using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class ExtractionWithConfigTests
{
    private static ExtractionOptions Options(SignWeaveConfig? config = null, string target = "typescript") => new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Test",
        Target = target,
        Config = config,
    };

    [Fact]
    public void ClientExclude_On_A_Record_Omits_It_From_Extracted_Types()
    {
        var compilation = CompilationFixture.Build("""
            using SignWeave;
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            [ClientExclude]
            public sealed record HiddenDto(int X);

            public sealed record VisibleDto(int Y);

            [ApiController, Route("api")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet] public ActionResult<VisibleDto> GetVisible() => default!;
                [HttpGet("hidden")] public ActionResult<HiddenDto> GetHidden() => default!;
            }
            """);

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options()).Model;

        Assert.DoesNotContain(model.Types, t => t.Name == "HiddenDto");
        Assert.Contains(model.Types, t => t.Name == "VisibleDto");
    }

    [Fact]
    public void Config_Exclude_Removes_Types_Matching_Glob()
    {
        // Multiple namespaces require separate source files or block-scoped namespaces.
        var compilation = CompilationFixture.Build(
        [
            """
            namespace Test.Contracts
            {
                public sealed record PublicDto(int X);
            }
            """,
            """
            namespace Test.Internal
            {
                public sealed record InternalDto(int Y);
            }
            """,
            """
            using Microsoft.AspNetCore.Mvc;
            namespace Test
            {
                [ApiController, Route("api")]
                public sealed class Api : ControllerBase
                {
                    [HttpGet] public ActionResult<Test.Contracts.PublicDto> A() => default!;
                    [HttpGet("internal")] public ActionResult<Test.Internal.InternalDto> B() => default!;
                }
            }
            """,
        ]);

        var config = new SignWeaveConfig
        {
            Targets = new List<TargetConfig>
            {
                new TargetConfig { Name = "typescript", Exclude = new List<string> { "Test.Internal.**" } },
            },
        };

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options(config)).Model;

        Assert.Contains(model.Types, t => t.Name == "PublicDto");
        Assert.DoesNotContain(model.Types, t => t.Name == "InternalDto");
    }

    [Fact]
    public void Config_Exclude_Removes_A_Controller_Named_By_Its_Full_Name()
    {
        // #193: a pattern names a type, so it can leave out one controller. This is how a
        // hand-written client and a generated one coexist while a project moves over.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test.Api;

            public sealed record Order(int Id);
            public sealed record Customer(int Id);

            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet] public ActionResult<Order> Get() => default!;
            }

            [ApiController, Route("customers")]
            public sealed class CustomersController : ControllerBase
            {
                [HttpGet] public ActionResult<Customer> Get() => default!;
            }
            """);

        var config = new SignWeaveConfig
        {
            Targets = new List<TargetConfig>
            {
                new TargetConfig { Name = "typescript", Exclude = new List<string> { "Test.Api.OrdersController" } },
            },
        };

        var result = SymbolExtractor.ExtractFromCompilation(compilation, Options(config));

        Assert.Equal(["Customers"], result.Model.Rest.Select(r => r.Name));
        Assert.Contains(result.Model.Types, t => t.Name == "Customer");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code != "SW1001");
    }

    [Fact]
    public void Config_Exclude_Removes_A_Hub_Named_By_Its_Full_Name()
    {
        var compilation = CompilationFixture.Build("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.SignalR;

            namespace Test.Api;

            public interface IFeedClient { Task Tick(int count); }
            public sealed class FeedHub : Hub<IFeedClient> { public Task Send(int count) => Task.CompletedTask; }

            public interface IAdminClient { Task Notify(string text); }
            public sealed class AdminHub : Hub<IAdminClient> { public Task Kick(string user) => Task.CompletedTask; }
            """);

        var config = new SignWeaveConfig
        {
            Targets = new List<TargetConfig>
            {
                new TargetConfig { Name = "typescript", Exclude = new List<string> { "Test.Api.AdminHub" } },
            },
        };

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options(config)).Model;

        Assert.Equal(["Feed"], model.Hubs.Select(h => h.Name));
    }

    [Fact]
    public void ClientRename_Changes_Emitted_Name()
    {
        var compilation = CompilationFixture.Build("""
            using SignWeave;
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            [ClientRename("PlayerProfile")]
            public sealed record Profile(string Name);

            [ApiController, Route("api")]
            public sealed class PlayersController : ControllerBase
            {
                [HttpGet] public ActionResult<Profile> Get() => default!;
            }
            """);

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options()).Model;

        Assert.Contains(model.Types, t => t.Name == "PlayerProfile");
        Assert.DoesNotContain(model.Types, t => t.Name == "Profile");
    }

    [Fact]
    public void No_Config_And_No_Attributes_Leaves_All_Types_Intact()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public sealed record A(int X);
            public sealed record B(int Y);

            [ApiController, Route("api")]
            public sealed class C : ControllerBase
            {
                [HttpGet] public ActionResult<A> GetA() => default!;
                [HttpGet("b")] public ActionResult<B> GetB() => default!;
            }
            """);

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options()).Model;

        Assert.Contains(model.Types, t => t.Name == "A");
        Assert.Contains(model.Types, t => t.Name == "B");
    }

    [Fact]
    public void Config_Serialization_Rest_PropertyNaming_Overrides_Detected_Policy()
    {
        // Program.cs explicitly configures REST as camelCase, so detection alone yields CamelCase.
        var compilation = CompilationFixture.Build(
        [
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
            """,
            """
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Foo(int X);
            [ApiController, Route("api")]
            public sealed class FooController : ControllerBase
            {
                [HttpGet] public ActionResult<Foo> Get() => default!;
            }
            """,
        ]);

        var config = new SignWeaveConfig
        {
            Serialization = new SerializationOverride
            {
                Rest = new SurfaceOverride { PropertyNaming = "snake_case" },
            },
        };

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options(config)).Model;

        // The config override wins over the detected CamelCase.
        Assert.Equal(NamingConvention.SnakeCase, model.Serialization.Rest.PropertyNaming);
    }

    [Fact]
    public void Config_Serialization_Rest_EnumNaming_Forces_String_Enum_Even_When_Converter_Registration_Is_Undetectable()
    {
        // Mirrors the real-world shape that defeats detection: converters are copied from a
        // shared JsonSerializerOptions via a loop, so the detector's literal
        // `new JsonStringEnumConverter(...)` match never fires and the enum would otherwise be
        // emitted as numeric (IntegerEnumWireFormat).
        var compilation = CompilationFixture.Build(
        [
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;

            var sharedOptions = new JsonSerializerOptions
            {
                Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
            };

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(json =>
            {
                foreach (var converter in sharedOptions.Converters)
                    json.JsonSerializerOptions.Converters.Add(converter);
            });
            """,
            """
            using Microsoft.AspNetCore.Mvc;
            namespace Test;

            public enum JobStatus { Accepted, Completed, Failed }

            public sealed record JobResult(JobStatus Status);

            [ApiController, Route("api")]
            public sealed class InvokesController : ControllerBase
            {
                [HttpGet] public ActionResult<JobResult> Get() => default!;
            }
            """,
        ]);

        var config = new SignWeaveConfig
        {
            Serialization = new SerializationOverride
            {
                Rest = new SurfaceOverride { EnumNaming = "camelCase" },
            },
        };

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options(config)).Model;

        var status = Assert.Single(model.Types.OfType<EnumType>());
        var wireFormat = Assert.IsType<StringEnumWireFormat>(status.WireFormat);
        Assert.Equal(NamingConvention.CamelCase, wireFormat.Naming);
    }

    [Fact]
    public void FilterMetadata_Is_Populated_For_The_Active_Target()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Test;

            public sealed record Foo(int X);

            [ApiController, Route("api")]
            public sealed class FooController : ControllerBase
            {
                [HttpGet] public ActionResult<Foo> Get() => default!;
            }
            """);

        var model = SymbolExtractor.ExtractFromCompilation(compilation, Options(target: "dotnet")).Model;

        var foo = model.Types.OfType<RecordType>().First(t => t.Name == "Foo");
        Assert.True(foo.Filter.PerTarget.ContainsKey("dotnet"));
        var decision = foo.Filter.PerTarget["dotnet"];
        Assert.True(decision.IsIncluded);
        Assert.Equal("Default", decision.Reason);
    }
    [Fact]
    public void Config_File_Warnings_Are_Reported_With_The_Extraction_Diagnostics()
    {
        // ADR 0022: SW5xxx from the config reach the same stream as every other warning (ADR 0021).
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            [ApiController, Route("t")] public sealed class TController : ControllerBase { [HttpGet] public ActionResult<int> Get() => 1; }
            """);
        var config = ConfigLoader.Parse("serialization:\n  rest:\n    enumNamng: camelCase\n");

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = config,
        });

        Assert.Contains(result.Diagnostics, d => d.Code == "SW5001" && d.Subject == "serialization.rest.enumNamng");
    }
}
