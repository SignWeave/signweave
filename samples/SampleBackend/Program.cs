using System.Text.Json;
using System.Text.Json.Serialization;
using SampleBackend.Orders;
using SampleBackend.Restaurants;
using SampleBackend.Seeding;
using SampleBackend.Tracking;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers()
    .AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));

// Actions that return IResult (TypedResults, Results<…>) write their responses with these HTTP JSON
// options, not with AddJsonOptions, so both get the same settings (ADR 0025, SW1002).
builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));

builder.Services
    .AddSignalR()
    .AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));

builder.Services.AddCors(o => o.AddPolicy("SamplesCors", p => p
    .WithOrigins(
        "http://localhost:5173", "http://localhost:5174", "http://localhost:5175", "http://localhost:5176",
        "http://localhost:4173", "http://localhost:4174", "http://localhost:4175", "http://localhost:4176",
        "http://localhost:3000")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()
    // Lets a browser frontend read the file name of a download (ADR 0026).
    .WithExposedHeaders("Content-Disposition")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IRestaurantStore>(_ => new InMemoryRestaurantStore(SeedData.Restaurants));
builder.Services.AddSingleton<IOrderStore, InMemoryOrderStore>();
builder.Services.AddSingleton<OrderLifecycleSimulator>();
builder.Services.AddSingleton<IOrderLifecycleScheduler>(sp => sp.GetRequiredService<OrderLifecycleSimulator>());
builder.Services.AddSingleton<IOrderTrackingQuery, OrderTrackingQuery>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OrderLifecycleSimulator>());

var app = builder.Build();

app.UseCors("SamplesCors");

app.MapControllers();
app.MapHub<OrderTrackingHub>("/hubs/order-tracking");
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Run();

static void ConfigureJson(JsonSerializerOptions o)
{
    o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
}

public partial class Program;
