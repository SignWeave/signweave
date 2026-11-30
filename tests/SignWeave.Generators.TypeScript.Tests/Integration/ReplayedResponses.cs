using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// Takes a generated TypeScript client through a whole round trip with a backend hosted in
/// memory, for what the backend answers and not only for what the client sends
/// (<see cref="RecordedRequests"/>). A script calls the client in Node twice:
/// <list type="number">
///   <item>with the recording adapter, so the test knows each request and sends it to the backend;</item>
///   <item>with an adapter that answers each call with what the backend answered, so the script
///   prints the arm the client makes of it.</item>
/// </list>
/// The script imports its adapter from <c>./recorder</c> and prints one line
/// <c>RESULT &lt;json&gt;</c> per call. Its calls must be the same, in the same order, in both runs.
/// </summary>
internal static class ReplayedResponses
{
    private const string Result = "RESULT ";

    /// <summary>An adapter that answers the n-th call with the n-th recorded answer.</summary>
    private const string Replay = """
        import type { HttpAdapter, HttpResponse } from "./runtime/http-adapter";

        const answers: { status: number; contentType: string | null; body: string }[] = __ANSWERS__;
        let next = 0;

        export const adapter: HttpAdapter = {
            async request() {
                const answer = answers[next++];
                if (answer === undefined) throw new Error("more calls than recorded answers");
                return {
                    status: answer.status,
                    headers: { get: (name) => (name.toLowerCase() === "content-type" ? answer.contentType : null) },
                    text: async () => answer.body,
                    blob: async () => new Blob(),
                    clone(this: HttpResponse): HttpResponse { return this; },
                };
            },
        };
        """;

    /// <param name="files">The generated client.</param>
    /// <param name="script"><c>main.ts</c>.</param>
    /// <param name="app">The hosted backend.</param>
    /// <param name="headers">The headers of the n-th request, e.g. who calls; null for none.</param>
    /// <returns>What the script printed as the result of each call, in order.</returns>
    public static Task<IReadOnlyList<JsonElement>> RoundTripAsync(
        IReadOnlyList<EmittedFile> files, string script, WebApplication app, IReadOnlyList<IReadOnlyDictionary<string, string>?> headers)
        => RoundTripAsync(files, script, app.GetTestClient(), headers);

    /// <param name="files">The generated client.</param>
    /// <param name="script"><c>main.ts</c>.</param>
    /// <param name="http">A client of the hosted backend.</param>
    /// <param name="headers">The headers of the n-th request; null when no request has any.</param>
    /// <returns>What the script printed as the result of each call, in order.</returns>
    public static async Task<IReadOnlyList<JsonElement>> RoundTripAsync(
        IReadOnlyList<EmittedFile> files, string script, HttpClient http, IReadOnlyList<IReadOnlyDictionary<string, string>?>? headers = null)
    {
        var generated = files.Select(file => (file.RelativePath, file.Contents)).ToList();

        // 1. What the client sends.
        var recorded = Lines(TypeScriptCheck.Run([.. generated, ("recorder.ts", RecordedRequests.Recorder), ("main.ts", script)], "main.ts"))
            .Where(line => !line.StartsWith(Result, StringComparison.Ordinal))
            .Select(RecordedRequest.Parse)
            .ToList();
        if (headers is not null)
            Assert.Equal(headers.Count, recorded.Count);

        // 2. What the backend answers.
        var answers = new List<object>();
        for (var i = 0; i < recorded.Count; i++)
        {
            using var request = new HttpRequestMessage(new HttpMethod(recorded[i].Method), recorded[i].Url);
            // The headers the client set itself: its header parameters (#240).
            foreach (var (name, value) in recorded[i].Headers)
                request.Headers.TryAddWithoutValidation(name, value);
            foreach (var (name, value) in headers?[i] ?? new Dictionary<string, string>())
                request.Headers.Add(name, value);
            if (recorded[i].Body is { } json)
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            if (recorded[i].Form.Count > 0)
            {
                // The values of a form as text; the recorder cannot carry a file's content.
                var form = new MultipartFormDataContent();
                foreach (var (key, value) in recorded[i].Form)
                    form.Add(new StringContent(value), key);
                request.Content = form;
            }
            using var response = await http.SendAsync(request);
            answers.Add(new
            {
                status = (int)response.StatusCode,
                contentType = response.Content.Headers.ContentType?.ToString(),
                body = await response.Content.ReadAsStringAsync(),
            });
        }

        // 3. What the client makes of it.
        var replay = Replay.Replace("__ANSWERS__", JsonSerializer.Serialize(answers), StringComparison.Ordinal);
        return Lines(TypeScriptCheck.Run([.. generated, ("recorder.ts", replay), ("main.ts", script)], "main.ts"))
            .Where(line => line.StartsWith(Result, StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line[Result.Length..]).RootElement.Clone())
            .ToList();
    }

    private static string[] Lines(string output)
        => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
