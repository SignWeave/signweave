using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using SampleBackend.Blazor;
using SampleBackend.Blazor.Services;
using SampleBackend.Client.Extensions;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// docs:begin blazor-register
builder.Services.AddSampleBackendClient(opts =>
{
    opts.BaseAddress = new Uri("http://localhost:5080/");
    // No auth in the public SampleBackend. Real backends would set:
    // opts.AccessTokenProvider = ct => Task.FromResult(_tokenStore.Token);
});
// docs:end blazor-register

// AppState is shared across the whole WASM app instance — Singleton.
builder.Services.AddSingleton<AppState>();

await builder.Build().RunAsync();
