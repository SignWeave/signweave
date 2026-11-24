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

public static class AuthAndHubs
{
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
        var everything = new NoteFilter(Text: null, Color: null, Tags: null, Page: 1, PageSize: 20);
        var result = await client.Rest.Notes.ListAsync(everything);
        if (result is not NotesListResult.Unauthorized || store.Current is not { } expired)
            return result;

        // The token is no longer accepted: renew the session and call once more.
        if (await client.Rest.Session.RefreshAsync(new RefreshRequest(expired.RefreshToken)) is not SessionRefreshResult.Ok renewed)
            return result;                                       // the session is over
        store.Current = renewed.Value;
        return await client.Rest.Notes.ListAsync(everything);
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
}
