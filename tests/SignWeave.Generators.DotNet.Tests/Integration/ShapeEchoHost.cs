using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary><c>ShapeEcho.ShapesController</c> on a test server, with one ignore condition.</summary>
internal sealed class ShapeEchoHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private ShapeEchoHost(WebApplication app)
    {
        _app = app;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public static async Task<ShapeEchoHost> StartAsync(JsonIgnoreCondition condition)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        ShapeEcho.Startup.Configure(builder.Services, condition).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(ShapeEcho.ShapesController).Assembly));
        });
        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return new ShapeEchoHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
    }
}
