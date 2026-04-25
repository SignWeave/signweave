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
            // Stop the simulator's BackgroundService timer and swap the scheduler action
            // surface for a no-op, so endpoint tests don't trigger lifecycle progression.
            // The simulator singleton itself stays registered because IOrderTrackingQuery
            // depends on it directly for snapshot reads (returns empty state when no orders
            // are tracked, which is what endpoint tests expect).
            services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
            services.RemoveAll<IOrderLifecycleScheduler>();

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
