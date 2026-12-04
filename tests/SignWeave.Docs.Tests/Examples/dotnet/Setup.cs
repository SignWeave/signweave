// docs:begin setup-usings
using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Extensions;
using Notebook.Client.Options;
using Notebook.Client.Rest;
// docs:end setup-usings

namespace DocsExamples;

public static class Setup
{
    // docs:begin register-client
    public static IServiceCollection AddNotebook(IServiceCollection services, Uri backend)
        => services.AddNotebookClient(options =>
        {
            options.BaseAddress = backend;                     // e.g. new Uri("https://api.example.com/")
        });
    // docs:end register-client

    // docs:begin create-client
    public static NotebookClient CreateClient(Uri backend)
        => new(new NotebookClientOptions { BaseAddress = backend });   // dispose it when you are done
    // docs:end create-client

    // docs:begin message-handler
    public static IServiceCollection AddNotebookWithHandlers(IServiceCollection services, Uri backend)
    {
        services.AddHttpClient("notebook")                                 // IHttpClientFactory
            .AddHttpMessageHandler(() => new CorrelationHandler());        // a DelegatingHandler of yours
        services.AddNotebookClient(options => options.BaseAddress = backend);
        services.AddOptions<NotebookClientOptions>()
            .Configure<IHttpMessageHandlerFactory>((options, handlers) =>
            {
                options.HttpMessageHandler = () => handlers.CreateHandler("notebook");   // REST and hubs
                options.DisposeHttpMessageHandlers = false;                            // the factory's to keep
            });
        return services;
    }
    // docs:end message-handler

    // docs:begin first-call
    public static async Task<string> ShowStatusAsync(INotebookClient client)
    {
        try
        {
            var status = await client.Rest.Status.GetAsync().EnsureSuccess();   // ServiceStatus
            return $"Version {status.Version}, {status.Notes} notes";
        }
        catch (ApiException e)                                          // an HttpRequestException
        {
            return $"The backend answered {e.Status}";                  // not the success of the call
        }
    }
    // docs:end first-call
}

/// <summary>Sends an id with every request; a handler of yours could as well log, retry or sign.</summary>
public sealed class CorrelationHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString("N"));
        return base.SendAsync(request, cancellationToken);
    }
}
