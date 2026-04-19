using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using SampleBackend.Blazor.Services;
using SampleBackend.Client.Rest;

// Top-level statements are avoided here because the .NET 11 preview Razor source
// generator emits enhanced #line directives that map back to .razor file paths;
// with LangVersion=preview, the C# 14 analyser incorrectly diagnoses CS8802
// ("only one compilation unit can have top-level statements") for those mapped
// positions. Using a static entry-point class avoids the false-positive entirely.
internal sealed partial class Program
{
    private static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddRazorPages();
        builder.Services.AddServerSideBlazor();

        // Match the backend's wire format. SampleBackend serializes with
        // CamelCase property naming and stringly-typed enums (also CamelCase),
        // see samples/SampleBackend/Program.cs::ConfigureJson. The generated
        // REST clients use whatever JsonSerializerOptions you hand them, so we
        // construct a single shared instance here that mirrors the server.
        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        // Register the generated REST clients as scoped services.
        // They share a named HttpClient pointed at the SampleBackend.
        builder.Services.AddHttpClient("SampleBackend", client =>
        {
            client.BaseAddress = new Uri("http://localhost:5080/");
        });

        builder.Services.AddScoped<IRestaurantsClient>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient("SampleBackend");
            return new RestaurantsClient(http, jsonOptions);
        });

        builder.Services.AddScoped<IOrdersClient>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient("SampleBackend");
            return new OrdersClient(http, jsonOptions);
        });

        // Register a factory function for building OrderTrackingHubClient so
        // each Order page instance creates its own HubConnection.
        builder.Services.AddTransient<Func<SampleBackend.Client.Hubs.IOrderTrackingHubClient>>(sp => () =>
        {
            var connection = new HubConnectionBuilder()
                .WithUrl("http://localhost:5080/hubs/order-tracking")
                .WithAutomaticReconnect()
                .Build();
            return new SampleBackend.Client.Hubs.OrderTrackingHubClient(connection);
        });

        builder.Services.AddScoped<AppState>();

        var app = builder.Build();

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
        }

        app.UseStaticFiles();
        app.UseRouting();

        app.MapBlazorHub();
        app.MapFallbackToPage("/_Host");

        app.Run();
    }
}
