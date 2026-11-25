using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #62: hub payloads follow the hub protocol's JSON options (<c>AddJsonProtocol</c>), controller
/// payloads those of <c>AddJsonOptions</c>; a type both use is described once where both write
/// it alike, and refused where they do not (ADR 0036). <c>SignalRJsonPremiseTests</c> holds the
/// premise against a hosted hub.
/// </summary>
public sealed class HubJsonContextTests
{
    private const string Usings = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Test;

        """;

    private const string Hub = """
        public enum OrderState { Placed, Shipped }
        public record OrderStatus(string OrderId, OrderState State, string? Note);
        public interface IOrderEvents { Task StatusChanged(OrderStatus status); }
        public class OrdersHub : Hub<IOrderEvents>
        {
            public OrderStatus Echo(OrderStatus status) => status;
            public int Ping() => 1;
        }
        """;

    private const string Controller = """
        public enum Priority { Low, VeryHigh }
        public record Ticket(string TicketId, Priority Priority);

        [ApiController, Route("tickets")]
        public class TicketsController : ControllerBase
        {
            [HttpGet] public ActionResult<Ticket> Get() => new Ticket("t", Priority.Low);
        }
        """;

    private const string SnakeHub = """
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR().AddJsonProtocol(o =>
                {
                    o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                    o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                    o.PayloadSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                });
            }
        }
        """;

    private const string Defaults = """
        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }
        }
        """;

    private const string HubsOnly = """
        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddSignalR();
        }
        """;

    [Fact]
    public void A_Type_Only_Hubs_Use_Follows_AddJsonProtocol()
    {
        var model = Extract(SnakeHub + Hub + Controller).Model;

        var status = model.Types.OfType<RecordType>().Single(t => t.Name == "OrderStatus");
        Assert.Equal(JsonSurfaces.Hubs, status.Surfaces);
        Assert.Same(model.Serialization.SignalR, model.Serialization.Of(status));
        Assert.Equal(NamingConvention.SnakeCase, model.Serialization.Of(status).PropertyNaming);
        // WhenWritingNull: the hub leaves a null note out.
        Assert.True(status.Fields.Single(f => f.Name == "Note").MayBeOmittedByServer);

        var state = model.Types.OfType<EnumType>().Single(t => t.Name == "OrderState");
        Assert.Equal(JsonSurfaces.Hubs, state.Surfaces);
        Assert.Equal(new StringEnumWireFormat(NamingConvention.AsWritten), state.WireFormat);
        Assert.Equal(["Placed", "Shipped"], state.Members.Select(m => m.WireName));
    }

    [Fact]
    public void A_Type_Only_Controllers_Use_Keeps_AddJsonOptions()
    {
        var model = Extract(SnakeHub + Hub + Controller).Model;

        var ticket = model.Types.Single(t => t.Name == "Ticket");
        Assert.Equal(JsonSurfaces.Rest, ticket.Surfaces);
        Assert.Same(model.Serialization.Rest, model.Serialization.Of(ticket));
        Assert.IsType<IntegerEnumWireFormat>(model.Types.OfType<EnumType>().Single(t => t.Name == "Priority").WireFormat);
    }

    [Fact]
    public void A_Backend_With_Hubs_Only_Has_The_Hub_Protocols_Defaults_And_No_Warning()
    {
        var result = Extract(HubsOnly + Hub);

        var status = result.Model.Types.Single(t => t.Name == "OrderStatus");
        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.Of(status).PropertyNaming);
        Assert.IsType<IntegerEnumWireFormat>(result.Model.Types.OfType<EnumType>().Single().WireFormat);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1001");
    }

    [Fact]
    public void Without_AddSignalR_The_Hub_Protocols_Defaults_Are_Assumed_And_Reported()
    {
        // A hub only runs with AddSignalR: where the call is not found it is elsewhere, and its
        // defaults are the likeliest options. They are a guess, which SW1001 says.
        var result = Extract(Hub);

        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.SignalR.PropertyNaming);
        var warning = result.Diagnostics.Single(d => d.Code == "SW1001");
        Assert.Equal("serialization.signalR", warning.Subject);
        Assert.Contains("serialization.signalR.*", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_SignalR_Keys_Of_The_Config_Win_Over_Detection_And_End_The_Warning()
    {
        var config = new SignWeaveConfig
        {
            Serialization = new SerializationOverride
            {
                SignalR = new SurfaceOverride { PropertyNaming = "kebab-case", EnumNaming = "camelCase", DefaultIgnoreCondition = "whenWritingNull" },
            },
        };
        var result = Extract(Hub, config: config);

        var signalR = result.Model.Serialization.SignalR;
        Assert.Equal((NamingConvention.KebabCase, NamingConvention.CamelCase, true, IgnoreCondition.WhenWritingNull),
            (signalR.PropertyNaming, signalR.DefaultEnumNaming, signalR.StringEnumsEnabled, signalR.DefaultIgnoreCondition));
        Assert.Equal(["placed", "shipped"], result.Model.Types.OfType<EnumType>().Single().Members.Select(m => m.WireName));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW1001");
        // The REST keys say nothing about hubs.
        Assert.Equal(NamingConvention.AsWritten, result.Model.Serialization.Rest.PropertyNaming);
    }

    [Fact]
    public void An_Unreadable_Policy_Of_AddJsonProtocol_Is_Reported_With_The_SignalR_Key()
    {
        var result = Extract("""
            public static class Startup
            {
                public static void Configure(IServiceCollection services, JsonNamingPolicy policy)
                    => services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.PropertyNamingPolicy = policy);
            }
            """ + Hub);

        Assert.Contains(result.Diagnostics, d => d.Code == "SW1003" && d.Subject == "serialization.signalR.propertyNaming");
    }

    [Fact]
    public void A_Type_Both_Use_And_Both_Write_Alike_Is_One_Type()
    {
        var model = Extract(Defaults + Hub + """
            [ApiController, Route("orders")]
            public class OrdersController : ControllerBase
            {
                [HttpGet] public ActionResult<OrderStatus> Get() => default!;
            }
            """).Model;

        var status = model.Types.Single(t => t.Name == "OrderStatus");
        Assert.Equal(JsonSurfaces.Rest | JsonSurfaces.Hubs, status.Surfaces);
        Assert.Same(model.Serialization.Rest, model.Serialization.Of(status));
    }

    private const string SharedOrders = """
        [ApiController, Route("orders")]
        public class OrdersController : ControllerBase
        {
            [HttpGet] public ActionResult<OrderStatus> Get() => default!;
        }
        """;

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    public void The_Hub_Members_That_Reach_A_Type_The_Two_Write_Differently_Are_Left_Out_For_The_TypeScript_Family(string target)
    {
        var result = Extract(SnakeHub + Hub + SharedOrders, target: target);

        // The type keeps its REST form, and the REST client is generated.
        var status = result.Model.Types.Single(t => t.Name == "OrderStatus");
        Assert.Equal(JsonSurfaces.Rest, status.Surfaces);
        Assert.Single(result.Model.Rest);
        var hub = result.Model.Hubs.Single();
        Assert.Equal(["Ping"], hub.ServerMethods.Select(m => m.Name));
        Assert.Empty(hub.ReceiverMethods);

        var reported = result.Diagnostics.Where(d => d.Code == "SW3022").ToDictionary(d => d.Subject, d => d.Message);
        Assert.Equal(["OrdersHub.Echo", "OrdersHub.StatusChanged"], reported.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("Test.OrderStatus", reported["OrdersHub.Echo"], StringComparison.Ordinal);
        Assert.Contains("'orderId' for REST and 'order_id' for hubs", reported["OrdersHub.Echo"], StringComparison.Ordinal);
        Assert.Contains("AddJsonProtocol", reported["OrdersHub.Echo"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_String_Enum_Of_AddJsonOptions_Behind_A_Plain_AddSignalR_Leaves_Out_The_Hub_Members_That_Use_It()
    {
        // The classic backend: a converter for MVC only. The REST client is generated as before.
        var result = Extract("""
            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
                    services.AddSignalR();
                }
            }
            """ + Hub + SharedOrders);

        var state = Assert.IsType<EnumType>(result.Model.Types.Single(t => t.Name == "OrderState"));
        Assert.IsType<StringEnumWireFormat>(state.WireFormat);
        var reported = result.Diagnostics.Where(d => d.Code == "SW3022").ToList();
        Assert.Equal(["OrdersHub.Echo", "OrdersHub.StatusChanged"], reported.Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("Test.OrderState", reported[0].Message, StringComparison.Ordinal);
        Assert.Contains("AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))", reported[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_One_Context_Is_A_Guess_A_Type_Both_Use_Keeps_The_Controllers_Form()
    {
        // AddSignalR is not found: the hubs' names are a guess, which SW1001 reports.
        var result = Extract("""
            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers();
            }
            """ + Hub + SharedOrders);

        var status = result.Model.Types.Single(t => t.Name == "OrderStatus");
        Assert.Equal(JsonSurfaces.Rest | JsonSurfaces.Hubs, status.Surfaces);
        Assert.Same(result.Model.Serialization.Rest, result.Model.Serialization.Of(status));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW1001" && d.Subject == "serialization.signalR");
    }

    [Fact]
    public void For_DotNet_Other_Property_Names_Are_Left_To_The_Options_Of_Each_Connection()
    {
        var model = Extract("""
            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    services.AddControllers();
                    services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
                }
            }
            """ + Hub + SharedOrders, target: "dotnet").Model;

        Assert.Equal(JsonSurfaces.Rest | JsonSurfaces.Hubs, model.Types.Single(t => t.Name == "OrderStatus").Surfaces);
    }

    [Fact]
    public void For_DotNet_An_Enum_The_Two_Write_Differently_Leaves_Out_The_Hub_Members_That_Reach_It()
    {
        var result = Extract(SnakeHub + Hub + SharedOrders, target: "dotnet");

        Assert.Equal(["Ping"], result.Model.Hubs.Single().ServerMethods.Select(m => m.Name));
        var reported = result.Diagnostics.Where(d => d.Code == "SW3022").ToList();
        Assert.Equal(2, reported.Count);
        Assert.All(reported, d => Assert.Contains("Test.OrderState", d.Message, StringComparison.Ordinal));
        Assert.All(reported, d => Assert.DoesNotContain("'orderId'", d.Message, StringComparison.Ordinal));
    }

    private static ExtractionResult Extract(string source, string target = "typescript", SignWeaveConfig? config = null)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config),
        });
    }
}
