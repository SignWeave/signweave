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

        return "ALL EXAMPLES RAN";
    }

    private static void Expect(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException($"Example failed: {what}");
    }
}
