// docs:begin auth-usings
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Options;
using Notebook.Client.Rest;
// docs:end auth-usings

namespace DocsExamples;

// docs:begin session-store
/// <summary>Where the application keeps its session; yours may be a secure store.</summary>
public sealed class SessionStore
{
    public Session? Current { get; set; }
}
// docs:end session-store

// docs:begin csrf-handler
/// <summary>Adds the header against CSRF to the writing requests: POST, PUT, PATCH, DELETE.</summary>
public sealed class CsrfHeaderHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head && request.Method != HttpMethod.Options)
            request.Headers.Add("X-CSRF-Protection", "1");
        return base.SendAsync(request, cancellationToken);
    }
}
// docs:end csrf-handler

public static class AuthAndHubs
{
    // docs:begin csrf-client
    public static NotebookClient CreateCookieSessionClient(Uri backend)
        => new(new NotebookClientOptions
        {
            BaseAddress = backend,
            // A new chain for each user of it; the HttpClientHandler keeps the session cookie.
            HttpMessageHandler = () => new CsrfHeaderHandler { InnerHandler = new HttpClientHandler() },
        });
    // docs:end csrf-client

    // docs:begin bearer
    public static NotebookClient CreateClient(Uri backend, SessionStore store)
        => new(new NotebookClientOptions
        {
            BaseAddress = backend,
            // Asked for every REST request, and by a hub connection when it connects. null: no token.
            AccessTokenProvider = _ => Task.FromResult(store.Current?.AccessToken),
        });
    // docs:end bearer

    // docs:begin sign-in
    public static async Task<bool> SignInAsync(INotebookClient client, SessionStore store, string user, string password)
    {
        if (await client.Rest.Session.OpenAsync(new Credentials(user, password)) is not SessionOpenResult.Ok ok)
            return false;                                        // Unauthorized: wrong password

        store.Current = ok.Value;
        return true;
    }
    // docs:end sign-in

    // docs:begin refresh
    public static async Task<NotesListResult> ListNotesAsync(INotebookClient client, SessionStore store)
    {
        var everything = new NoteFilter();
        var sent = store.Current;
        var result = await client.Rest.Notes.ListAsync(everything);
        if (result is not NotesListResult.Unauthorized || sent is null)
            return result;

        // The token is no longer accepted: renew the session, unless another call has done it.
        if (store.Current?.AccessToken == sent.AccessToken)
        {
            var renewed = await client.Rest.Session.RefreshAsync(new RefreshRequest(sent.RefreshToken));
            // Signed out, or in again, meanwhile: the answer is about a session that is gone.
            if (store.Current?.AccessToken == sent.AccessToken)
            {
                if (renewed is not SessionRefreshResult.Ok ok)
                    return result;                               // the session is over
                store.Current = ok.Value;
            }
        }
        return store.Current is null ? result : await client.Rest.Notes.ListAsync(everything);
    }
    // docs:end refresh

    // docs:begin hub
    public static async Task<(int Count, IDisposable Subscription)> WatchNotesAsync(INotebookClient client, Action<Note> onChange)
    {
        var hub = client.Hubs.Notes;

        var subscription = hub.OnNoteChanged(onChange);          // a typed event; this does not connect yet
        var count = await hub.CountNotesAsync();                 // a typed hub method; the first call connects
        return (count, subscription);                            // dispose the subscription to end it
    }
    // docs:end hub

    // docs:begin hub-lifecycle
    public static async Task<string> ReconnectAsync(INotebookClient client)
    {
        var hub = client.Hubs.Notes;
        using var closed = hub.OnClosed(error =>
        {
            Console.WriteLine($"The connection closed: {error?.Message ?? "it was stopped"}");
            return Task.CompletedTask;
        });

        // A connection reads its token when it connects. After the token changed, connect again:
        await hub.RestartAsync();
        return $"{hub.State}, connection {hub.ConnectionId}";    // Connected
    }
    // docs:end hub-lifecycle

    // docs:begin hub-shutdown
    /// <summary>Ends the client. False: the limit was over first, and the disposal goes on in the background.</summary>
    public static async Task<bool> ShutDownAsync(
        IAsyncDisposable client,                                 // the façade
        CancellationTokenSource calls,                           // its token went to the application's own calls
        IEnumerable<IDisposable> subscriptions,
        TimeSpan limit)
    {
        calls.Cancel();                                          // first those calls
        foreach (var subscription in subscriptions)              // and the subscriptions
            subscription.Dispose();

        var closing = client.DisposeAsync().AsTask();            // ends a start under way, stops the connections
        if (await Task.WhenAny(closing, Task.Delay(limit)).ConfigureAwait(false) == closing)
        {
            await closing.ConfigureAwait(false);                 // throws what the disposal threw
            return true;
        }

        // Nobody awaits it any more: observe its exception, or log it here.
        _ = closing.ContinueWith(late => late.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return false;
    }
    // docs:end hub-shutdown
}
