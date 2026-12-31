// docs:begin responses-usings
using System.Text.Json;
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
using Reporting.Client;
using Reporting.Client.Rest;
using ApiException = Notebook.Client.ApiException;   // each client has its own; Reporting.Client has one too
using ApiResult = Notebook.Client.ApiResult;         // the same
// docs:end responses-usings

namespace DocsExamples;

public static class Responses
{
    // docs:begin arms
    public static async Task<Note?> FindNoteAsync(INotebookClient client, int id)
    {
        switch (await client.Rest.Notes.GetAsync(id))
        {
            case NotesGetResult.Ok ok:
                return ok.Value;                                            // Note
            case NotesGetResult.NotFound notFound:
                Console.WriteLine(notFound.Value?.Title ?? "Not found");    // ProblemDetails, if the 404 has one
                return null;
            case NotesGetResult.Unauthorized:
                throw new InvalidOperationException("Sign in first.");
            case NotesGetResult.Unexpected unexpected:
                // The catch-all arm: a status the operation does not declare, with the response's text.
                throw new InvalidOperationException($"GET /notes/{id} answered {unexpected.Status}: {unexpected.Body}");
            default:
                throw new InvalidOperationException();
        }
    }
    // docs:end arms

    // docs:begin ensure-success
    public static async Task<Note?> NoteOrNullAsync(INotebookClient client, int id)
    {
        try
        {
            return await client.Rest.Notes.GetAsync(id).EnsureSuccess();   // Note, or an ApiException
        }
        catch (ApiException e) when (e.Result is NotesGetResult.NotFound)
        {
            // e.Status, e.Headers and e.Body (the text) say what arrived; e.Result is the arm.
            return null;
        }
    }
    // docs:end ensure-success

    // docs:begin error-display
    /// <summary>What the application shows for an error, whatever operation failed.</summary>
    public static IReadOnlyList<string> MessagesOf(HttpRequestException error)
    {
        if (error is not ApiException answered)
            return ["The server could not be reached."];                                // no response: the network

        if (answered.ValidationErrors is { Count: > 0 } errors)
            return [.. errors.SelectMany(field => field.Value.Select(text => $"{field.Key}: {text}"))];
        return [answered.Problem?.Detail ?? answered.Problem?.Title ?? $"The server answered {answered.Status}."];
    }
    // docs:end error-display

    // docs:begin any-result
    /// <summary>What the application shows for a result, whatever operation it is of; null for a success.</summary>
    public static string? ErrorOf(ApiResult result)
        => result.IsSuccess ? null : result.Problem?.Title ?? $"The server answered {result.Status}.";
    // docs:end any-result

    // docs:begin validation
    public static async Task<(Note? Note, string[] Errors)> AddNoteAsync(INotebookClient client, string title)
        => await client.Rest.Notes.CreateAsync(new NoteDraft(title, Color: NoteColor.Yellow)) switch
        {
            NotesCreateResult.Created created => (created.Value, []),
            // HttpValidationProblemDetails: the messages per field.
            NotesCreateResult.BadRequest refused => (null, refused.Value?.Errors.GetValueOrDefault("title") ?? ["The note was refused."]),
            var other => throw new InvalidOperationException($"POST /notes answered {other}"),
        };
    // docs:end validation

    // docs:begin catch-all
    public static string Describe(NotesGetResult.Unexpected unexpected)
        // Body is always the response's text. Json is there as well when the response said it
        // is JSON and the text parsed.
        => unexpected.Json is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("message", out var message)
            ? message.GetString() ?? ""
            : $"HTTP {unexpected.Status}: {unexpected.Body}";
    // docs:end catch-all

    // docs:begin cancel
    public static async Task<NotesListResult> ListWithTimeoutAsync(INotebookClient client, TimeSpan timeout)
    {
        // A CancellationToken is the last parameter of every method.
        using var cancellation = new CancellationTokenSource(timeout);
        var everything = new NoteFilter();
        return await client.Rest.Notes.ListAsync(everything, cancellation.Token);
    }
    // docs:end cancel

    // docs:begin global-arm
    public static async Task<string> ReportTitleAsync(IReportingClient client, int id)
        => await client.Rest.Reports.GetAsync(id) switch
        {
            ReportsGetResult.Ok ok => ok.Value.Title,                       // Report
            // The global arm: declared once for the whole API, typed with its body.
            ReportsGetResult.InternalServerError failed => $"Failed: {failed.Value?.Message ?? "no details"}",
            ReportsGetResult.Unexpected unexpected => $"HTTP {unexpected.Status}",
            _ => throw new InvalidOperationException(),
        };
    // docs:end global-arm
}
