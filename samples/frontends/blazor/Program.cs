using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using SampleBackend.Blazor;
using SampleBackend.Blazor.Services;
using SampleBackend.Client.Rest;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Match the backend's wire format. SampleBackend serializes with CamelCase
// property naming and stringly-typed enums (also CamelCase),
// see samples/SampleBackend/Program.cs::ConfigureJson.
var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
};

// Single HttpClient, BaseAddress = SampleBackend.
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri("http://localhost:5080/") });

builder.Services.AddScoped<IRestaurantsClient>(sp =>
    new RestaurantsClient(sp.GetRequiredService<HttpClient>(), jsonOptions));

builder.Services.AddScoped<IOrdersClient>(sp =>
    new OrdersClient(sp.GetRequiredService<HttpClient>(), jsonOptions));

// Hub client factory — one HubConnection per Order page instance.
builder.Services.AddTransient<Func<SampleBackend.Client.Hubs.IOrderTrackingHubClient>>(_ => () =>
{
    var connection = new HubConnectionBuilder()
        .WithUrl("http://localhost:5080/hubs/order-tracking")
        .WithAutomaticReconnect()
        .Build();
    return new SampleBackend.Client.Hubs.OrderTrackingHubClient(connection);
});

// AppState is shared across the whole WASM app instance — Singleton.
builder.Services.AddSingleton<AppState>();

await builder.Build().RunAsync();
