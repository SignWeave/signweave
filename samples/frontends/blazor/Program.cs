using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using SampleBackend.Blazor;
using SampleBackend.Blazor.Services;
using SampleBackend.Client.Rest;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Single HttpClient, BaseAddress = SampleBackend.
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri("http://localhost:5080/") });

// Generated client constructors now default JsonSerializerOptions from
// the backend's wire-format. Pass a custom JsonSerializerOptions only if
// you need overrides beyond the IR-derived default.
builder.Services.AddScoped<IRestaurantsClient>(sp =>
    new RestaurantsClient(sp.GetRequiredService<HttpClient>()));

builder.Services.AddScoped<IOrdersClient>(sp =>
    new OrdersClient(sp.GetRequiredService<HttpClient>()));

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
