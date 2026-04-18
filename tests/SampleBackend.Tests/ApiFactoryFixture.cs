using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SampleBackend.Tests.Tracking;
using SampleBackend.Tracking;

namespace SampleBackend.Tests;

public class ApiFactoryFixture : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            // Replace the real simulator + hosted service with a no-op for endpoint tests.
            services.RemoveAll<OrderLifecycleSimulator>();
            services.RemoveAll<IOrderLifecycleScheduler>();
            services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();

            services.AddSingleton<IOrderLifecycleScheduler, NoOpLifecycleScheduler>();
        });
    }
}

public sealed class LiveSimulatorApiFactoryFixture : ApiFactoryFixture
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Skip the base-class no-op replacement: we want the real simulator.
        builder.ConfigureServices(_ => { });
    }
}
