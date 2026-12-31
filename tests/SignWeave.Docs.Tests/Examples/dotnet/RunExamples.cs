using Microsoft.Extensions.DependencyInjection;
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
using Notebook.Client.Options;
using Lighthouse.Client;
using Lighthouse.Client.Options;
using Reporting.Client;
using Reporting.Client.Options;

namespace DocsExamples;

/// <summary>
/// Runs every example of this folder against the example backends (DocsExamplesTests). Not shown
/// in the documentation.
/// </summary>
public static class RunExamples
{
    public static async Task<string> RunAsync(Uri backend, Uri csrfBackend, Uri lighthouseBackend)
    {
        // Getting started: with dependency injection, and without.
        await using var services = Setup.AddNotebook(new ServiceCollection(), backend).BuildServiceProvider();
        var injected = services.GetRequiredService<INotebookClient>();
        Expect(await Setup.ShowStatusAsync(injected) == "Version 1.4.0, 0 notes", "the first call");
        await using (var handled = Setup.AddNotebookWithHandlers(new ServiceCollection(), backend).BuildServiceProvider())
            Expect(await Setup.ShowStatusAsync(handled.GetRequiredService<INotebookClient>()) == "Version 1.4.0, 0 notes", "a handler of IHttpClientFactory");
        await using var anonymous = Setup.CreateClient(backend);
        Expect(await Responses.FindNoteAsync(anonymous, 1).ContinueWith(t => t.Exception?.InnerException?.Message) == "Sign in first.", "the 401 arm");

        // Signing in, and a client that sends the token.
        var store = new SessionStore();
        await using var client = AuthAndHubs.CreateClient(backend, store);
        Expect(!await AuthAndHubs.SignInAsync(client, store, "ann", "wrong"), "a wrong password is the 401 arm");
        Expect(await AuthAndHubs.SignInAsync(client, store, "ann", "secret"), "sign in");

        // Response arms.
        var (added, _) = await Responses.AddNoteAsync(client, "Milk");
        Expect(added is { Color: NoteColor.Yellow }, "the 201 arm");
        var (_, errors) = await Responses.AddNoteAsync(client, " ");
        Expect(errors is ["A note needs a title."], "the 400 arm");
        Expect((await Responses.FindNoteAsync(client, added!.Id))?.Title == "Milk", "the 200 arm");
        Expect(await Responses.FindNoteAsync(client, 999) is null, "the 404 arm");
        Expect((await Responses.NoteOrNullAsync(client, added.Id))?.Title == "Milk", "EnsureSuccess() gives the body");
        Expect(await Responses.NoteOrNullAsync(client, 999) is null, "EnsureSuccess() throws the 404 arm");
        Expect(await Responses.NoteOrNullAsync(anonymous, 1).ContinueWith(t => (t.Exception?.InnerException as Notebook.Client.ApiException)?.Status) == 401, "EnsureSuccess() throws the 401 arm");
        Expect(Responses.Describe(new NotesGetResult.Unexpected(502, "Bad Gateway")) == "HTTP 502: Bad Gateway", "the catch-all arm");

        // One error display: the same method for the errors of three operations, and for no response.
        static async Task<string> ShownAsync(Task call)
            => string.Join(",", Responses.MessagesOf((HttpRequestException)(await call.ContinueWith(t => t.Exception!.InnerException!))));
        Expect(await ShownAsync(client.Rest.Notes.CreateAsync(new NoteDraft(" ")).EnsureSuccess()) == "title: A note needs a title.", "the error display: a validation error");
        Expect(await ShownAsync(client.Rest.Notes.GetAsync(999).EnsureSuccess()) == "There is no note 999.", "the error display: the title of a problem");
        Expect(await ShownAsync(anonymous.Rest.Notes.ListAsync(new NoteFilter()).EnsureSuccess()) == "The server answered 401.", "the error display: no problem");
        Expect(Responses.MessagesOf(new HttpRequestException("refused")) is ["The server could not be reached."], "the error display: no response");
        // Without an exception: one method for the results of every operation.
        Expect(Responses.ErrorOf(await client.Rest.Notes.GetAsync(added.Id)) is null, "any result: a success");
        Expect(Responses.ErrorOf(await client.Rest.Notes.GetAsync(999)) == "There is no note 999.", "any result: the title of a problem");
        Expect(Responses.ErrorOf(await anonymous.Rest.Notes.ListAsync(new NoteFilter())) == "The server answered 401.", "any result: no problem");

        // A query object.
        var yellow = await QueryAndFiles.YellowNotesAsync(client, "mil");
        Expect(yellow is [{ Title: "Milk" }], "the query object");

        // The token expires: the call is answered with 401, the session is renewed, and the call is repeated.
        using (var http = new HttpClient())
            (await http.PostAsync(new Uri(backend, "test/expire-tokens"), null)).EnsureSuccessStatusCode();
        Expect(await Responses.ListWithTimeoutAsync(client, TimeSpan.FromSeconds(10)) is NotesListResult.Unauthorized, "an expired token is the 401 arm");
        Expect(await AuthAndHubs.ListNotesAsync(client, store) is NotesListResult.Ok { Value.Total: 1 }, "a call after the session was renewed");
        await RenewalAfterSignOutAsync();

        // Files.
        var folder = Directory.CreateTempSubdirectory("signweave-docs-").FullName;
        try
        {
            var source = Path.Combine(folder, "hello.txt");
            await File.WriteAllTextAsync(source, "hello");
            var attachment = await QueryAndFiles.AttachAsync(client, source, "greeting");
            Expect(attachment is { FileName: "hello.txt", Size: 5, Caption: "greeting" }, "the upload");
            var exported = await QueryAndFiles.SaveExportAsync(client, folder);
            Expect(Path.GetFileName(exported) == "attachments.csv" && await File.ReadAllTextAsync(exported) == $"{attachment.Id},hello.txt,5", "the download");
            using var copy = new MemoryStream();
            Expect(await QueryAndFiles.DownloadToAsync(client, attachment.Id, copy) && copy.Length == 5, "the file arm of a download");
            Expect(!await QueryAndFiles.DownloadToAsync(client, 999, copy), "the 404 arm of a download");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // A header against CSRF with the writing requests only, against the backend behind the rule.
        await using (var cookieSession = AuthAndHubs.CreateCookieSessionClient(csrfBackend))
        {
            Expect(await cookieSession.Rest.Status.GetAsync() is StatusGetResult.Ok, "the CSRF header: a reading request");
            Expect(await cookieSession.Rest.Session.OpenAsync(new Credentials("ann", "wrong")) is SessionOpenResult.Unauthorized, "the CSRF header: a writing request");
        }
        await using (var withoutHandler = new NotebookClient(new NotebookClientOptions { BaseAddress = csrfBackend }))
            Expect(await withoutHandler.Rest.Session.OpenAsync(new Credentials("ann", "wrong")) is SessionOpenResult.Unexpected { Status: 403 }, "the rule refuses a writing request without the header");
        // The handler serves the hub's negotiation as well.
        var csrfStore = new SessionStore();
        await using (var withHub = new NotebookClient(new NotebookClientOptions
        {
            BaseAddress = csrfBackend,
            AccessTokenProvider = _ => Task.FromResult(csrfStore.Current?.AccessToken),
            HttpMessageHandler = () => new CsrfHeaderHandler { InnerHandler = new HttpClientHandler() },
        }))
        {
            Expect(await AuthAndHubs.SignInAsync(withHub, csrfStore, "ann", "secret"), "the CSRF header: sign in");
            Expect(await withHub.Hubs.Notes.CountNotesAsync() >= 0, "the hub through the handler");
        }

        // A global arm.
        await using var reporting = new ReportingClient(new ReportingClientOptions { BaseAddress = backend });
        Expect(await Responses.ReportTitleAsync(reporting, 1) == "Report 1", "the 200 arm next to a global arm");
        Expect(await Responses.ReportTitleAsync(reporting, 13) == "Failed: Report 13 cannot be built.", "the global arm");

        // A plain problem or a validation problem, told apart by the member the backend writes.
        await using var lighthouse = new LighthouseClient(new LighthouseClientOptions { BaseAddress = lighthouseBackend });
        Expect(await Problems.RenameLanternAsync(lighthouse, 1, "Harbour") == "Harbour", "the 200 arm next to the pair");
        var validation = await Problems.RenameLanternAsync(lighthouse, 1, null!);
        Expect(validation.Contains("required", StringComparison.Ordinal), $"the validation problem: {validation}");
        var plain = await Problems.RenameLanternAsync(lighthouse, 0, "Harbour");
        Expect(plain == "Lantern 0 cannot be renamed.", $"the plain problem: {plain}");
        // Without the key: the errors of a validation problem read from the extension data.
        var untold = System.Text.Json.JsonSerializer.Deserialize<Lighthouse.Client.Contracts.ProblemDetails>("""{"title":"Invalid","errors":{"name":["The Name field is required."]}}""");
        Expect(Problems.ErrorsOf(untold) is { } untoldErrors && untoldErrors["name"] is ["The Name field is required."], "the errors of an untold validation problem");
        Expect(Problems.ErrorsOf(new Lighthouse.Client.Contracts.ProblemDetails(null, "Refused", 400, null, null)) is null, "a plain problem without extensions");
        Expect(Problems.ErrorsOf(null) is null, "no body");

        // A hub.
        var changed = new TaskCompletionSource<Note>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (count, subscription) = await AuthAndHubs.WatchNotesAsync(client, note => changed.TrySetResult(note));
        Expect(count == 1, "the hub method");
        await Responses.AddNoteAsync(client, "Bread");
        Expect((await changed.Task.WaitAsync(TimeSpan.FromSeconds(10))).Title == "Bread", "the hub event");
        subscription.Dispose();
        Expect((await AuthAndHubs.ReconnectAsync(client)).StartsWith("Connected, connection ", StringComparison.Ordinal), "the hub lifecycle");

        await ShutDownAsync(backend, store);

        return "ALL EXAMPLES RAN";
    }

    /// <summary>The user signs out, or in again, while the renewal is on its way (#423).</summary>
    private static async Task RenewalAfterSignOutAsync()
    {
        foreach (var next in new[] { null, new Session("b0", "refresh-b0") })
        {
            foreach (var renewed in new[] { true, false })
            {
                var store = new SessionStore { Current = new Session("a0", "refresh-a0") };
                await using var client = new NotebookClient(new NotebookClientOptions
                {
                    BaseAddress = new Uri("http://localhost/"),
                    AccessTokenProvider = _ => Task.FromResult(store.Current?.AccessToken),
                    HttpMessageHandler = () => new RenewalHandler(renewed, () => store.Current = next),
                });
                var result = await AuthAndHubs.ListNotesAsync(client, store);
                var what = $"signed {(next is null ? "out" : "in again")} during a renewal ({renewed})";
                Expect(store.Current == next, $"{what}: {store.Current?.AccessToken}");
                Expect(next is null ? result is NotesListResult.Unauthorized : result is NotesListResult.Ok, $"{what}: {result.GetType().Name}");
            }
        }

        // Another call renews the session before the 401 arrives: no second renewal.
        var shared = new SessionStore { Current = new Session("a0", "refresh-a0") };
        var renewals = 0;
        await using var second = new NotebookClient(new NotebookClientOptions
        {
            BaseAddress = new Uri("http://localhost/"),
            AccessTokenProvider = _ => Task.FromResult(shared.Current?.AccessToken),
            HttpMessageHandler = () => new RenewalHandler(true, () => renewals++, () => shared.Current = new Session("b0", "refresh-b0")),
        });
        Expect(await AuthAndHubs.ListNotesAsync(second, shared) is NotesListResult.Ok && renewals == 0, $"renewed by another call: {renewals} renewals");
    }

    /// <summary>A backend that accepts the token b0 only. The session can change while it answers.</summary>
    private sealed class RenewalHandler(bool renewed, Action duringRenewal, Action? duringCall = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isRenewal = request.RequestUri!.AbsolutePath == "/session/refresh";
            if (isRenewal)
                duringRenewal();
            else
                duringCall?.Invoke();
            var body = isRenewal
                ? renewed ? """{"accessToken":"a1","refreshToken":"refresh-a1"}""" : null
                : request.Headers.Authorization?.Parameter == "b0" ? """{"items":[],"total":0}""" : null;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>The end of a client within a time limit, for what the guide says about it.</summary>
    private static async Task ShutDownAsync(Uri backend, SessionStore store)
    {
        var enough = TimeSpan.FromSeconds(20);

        // A connection that is up, and a handler that is still running, which the disposal does not wait for.
        var connected = AuthAndHubs.CreateClient(backend, store);
        using var handling = new SemaphoreSlim(0);
        using var handlerMayEnd = new SemaphoreSlim(0);
        var (_, subscription) = await AuthAndHubs.WatchNotesAsync(connected, _ =>
        {
            handling.Release();
            handlerMayEnd.Wait();
        });
        await Responses.AddNoteAsync(connected, "Tea");
        Expect(await handling.WaitAsync(enough), "the event before the end");
        Expect(await AuthAndHubs.ShutDownAsync(connected, new CancellationTokenSource(), [subscription], enough), "the end of a connected client");
        handlerMayEnd.Release();
        Expect(connected.Hubs.Notes.State == Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected, "the connection is stopped");
        Expect(await Failure(connected.Hubs.Notes.CountNotesAsync()) is ObjectDisposedException, "a call after the end");

        // The façade in a container, which disposes it.
        var services = Setup.AddNotebook(new ServiceCollection(), backend).BuildServiceProvider();
        var hub = services.GetRequiredService<INotebookClient>().Hubs.Notes;
        Expect(await AuthAndHubs.ShutDownAsync(services, new CancellationTokenSource(), [], enough), "the end of a container");
        Expect(await Failure(hub.StartAsync()) is ObjectDisposedException, "a start after the end of the container");
        // Disposed without await, a container refuses: the façade only implements IAsyncDisposable (#424).
        await using var synchronous = Setup.AddNotebook(new ServiceCollection(), backend).BuildServiceProvider();
        synchronous.GetRequiredService<INotebookClient>();
        Expect(await Failure(Task.Run(synchronous.Dispose)) is InvalidOperationException, "the synchronous disposal of a container");

        // A server that does not answer: the application's own call ends with its token, another one
        // with the client. Both the call and the end are the window's, whose thread is blocked meanwhile.
        var window = new WindowThread();
        foreach (var own in (bool[])[true, false])
        {
            var silent = new SilentServer(observesItsToken: true);
            var starting = silent.CreateClient();
            using var calls = new CancellationTokenSource();
            var count = await window.InvokeAsync(() => starting.Hubs.Notes.CountNotesAsync(own ? calls.Token : CancellationToken.None));
            Expect(await silent.Asked.WaitAsync(enough) == window, "a handler is asked on the thread that began the start");
            Expect(await window.InvokeAsync(() => AuthAndHubs.ShutDownAsync(starting, calls, [], enough).GetAwaiter().GetResult()), "the end of a client that is starting");
            var failure = await Failure(count);
            Expect(own ? failure is OperationCanceledException cancelled && cancelled.CancellationToken == calls.Token : failure is ObjectDisposedException, $"the call that was starting: {failure}");
        }

        // A provider that waits, for a sign-in for example. It passes its token on, and still holds
        // the disposal where it needs the blocked thread to go on.
        foreach (var needsTheThread in (bool[])[false, true])
        {
            var asked = new TaskCompletionSource<SynchronizationContext?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var signingIn = new NotebookClient(new NotebookClientOptions
            {
                BaseAddress = new Uri("http://silent.test"),
                AccessTokenProvider = async ct =>
                {
                    asked.TrySetResult(SynchronizationContext.Current);
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(needsTheThread);
                    return null;
                },
            });
            var count = await window.InvokeAsync(() => signingIn.Hubs.Notes.CountNotesAsync());
            Expect(await asked.Task.WaitAsync(enough) == window, "a provider is asked on the thread that began the start");
            var limit = needsTheThread ? TimeSpan.FromMilliseconds(200) : enough;
            var ended = await window.InvokeAsync(() => AuthAndHubs.ShutDownAsync(signingIn, new CancellationTokenSource(), [], limit).GetAwaiter().GetResult());
            Expect(ended != needsTheThread, $"the end of a client whose provider needs the blocked thread ({needsTheThread})");
            Expect(await Failure(count) is ObjectDisposedException, "the call whose provider waited"); // also once the thread is free again
        }

        // What does not observe its token holds the disposal: the limit ends the wait, and the
        // disposal goes on.
        var stubborn = new SilentServer(observesItsToken: false);
        var late = stubborn.CreateClient();
        var lateCall = late.Hubs.Notes.CountNotesAsync();
        await stubborn.Asked.WaitAsync(enough);
        Expect(!await AuthAndHubs.ShutDownAsync(late, new CancellationTokenSource(), [], TimeSpan.FromMilliseconds(50)), "the limit");
        Expect(!lateCall.IsCompleted && !stubborn.Disposed.IsCompleted, "the disposal is not over");
        stubborn.Answer();
        await stubborn.Disposed.WaitAsync(enough);
        Expect(await Failure(lateCall) is ObjectDisposedException, "the call that held the disposal");
    }

    private static async Task<Exception?> Failure(Task call)
    {
        try
        {
            await call.WaitAsync(TimeSpan.FromSeconds(20));
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>A server that accepts the negotiation of a hub and does not answer it.</summary>
    private sealed class SilentServer(bool observesItsToken) : HttpMessageHandler
    {
        private readonly TaskCompletionSource<SynchronizationContext?> _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes with the first request, with the context it was sent in.</summary>
        public Task<SynchronizationContext?> Asked => _asked.Task;

        /// <summary>Completes when the connection has let go of the handler.</summary>
        public Task Disposed => _disposed.Task;

        public void Answer() => _answer.SetResult();

        public NotebookClient CreateClient()
            => new(new NotebookClientOptions { BaseAddress = new Uri("http://silent.test"), HttpMessageHandler = () => this });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _asked.TrySetResult(SynchronizationContext.Current);
            await _answer.Task.WaitAsync(observesItsToken ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
        }

        protected override void Dispose(bool disposing)
        {
            _disposed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    /// <summary>The one thread of a desktop application's windows: what is posted to it waits while the thread is blocked.</summary>
    private sealed class WindowThread : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _posted = [];

        public WindowThread() => new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var next in _posted.GetConsumingEnumerable())
                next();
        })
        { IsBackground = true }.Start();

        public override void Post(SendOrPostCallback d, object? state) => _posted.Add(() => d(state));

        /// <summary>Runs an event handler of a window, such as the one that closes it.</summary>
        public Task<T> InvokeAsync<T>(Func<T> handler)
        {
            var ran = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _posted.Add(() =>
            {
                try { ran.SetResult(handler()); }
                catch (Exception e) { ran.SetException(e); }
            });
            return ran.Task;
        }
    }

    private static void Expect(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException($"Example failed: {what}");
    }
}
