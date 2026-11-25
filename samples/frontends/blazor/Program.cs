using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using SampleBackend.Blazor;
using SampleBackend.Blazor.Services;
using SampleBackend.Client.Extensions;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The backend listens on http://localhost:5080/ in development. Behind a proxy that forwards its
// paths, such as the Docker demo's (samples/compose.yaml), wwwroot/appsettings.json sets "Backend"
// to an address relative to the page, "/" for the page's own origin.
var backend = builder.Configuration["Backend"] is { Length: > 0 } configured
    ? new Uri(new Uri(builder.HostEnvironment.BaseAddress), configured)
    : new Uri("http://localhost:5080/");

// docs:begin blazor-register
builder.Services.AddSampleBackendClient(opts =>
{
    opts.BaseAddress = backend;                            // e.g. new Uri("http://localhost:5080/")
    // No auth in the public SampleBackend. Real backends would set:
    // opts.AccessTokenProvider = ct => Task.FromResult(_tokenStore.Token);
});
// docs:end blazor-register

// AppState is shared across the whole WASM app instance — Singleton.
builder.Services.AddSingleton<AppState>();

await builder.Build().RunAsync();
