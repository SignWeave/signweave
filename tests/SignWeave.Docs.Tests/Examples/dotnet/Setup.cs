// docs:begin setup-usings
using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Extensions;
using Notebook.Client.Options;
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

    // docs:begin first-call
    public static async Task<string> ShowStatusAsync(INotebookClient client)
    {
        try
        {
            var status = await client.Rest.Status.GetAsync();          // ServiceStatus
            return $"Version {status.Version}, {status.Notes} notes";
        }
        catch (HttpRequestException e)
        {
            return $"The backend answered {(int?)e.StatusCode}";       // a status that is not 2xx
        }
    }
    // docs:end first-call
}
