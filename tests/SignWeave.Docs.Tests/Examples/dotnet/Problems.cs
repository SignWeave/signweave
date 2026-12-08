using Lighthouse.Client;
using Lighthouse.Client.Contracts;
using Lighthouse.Client.Rest;

namespace DocsExamples;

public static class Problems
{
    // docs:begin problem-kinds
    public static async Task<string> RenameLanternAsync(ILighthouseClient client, int id, string name)
        => await client.Rest.Lanterns.RenameAsync(id, new LanternDraft(name)) switch
        {
            LanternsRenameResult.Ok ok => ok.Value.Name,                                   // Lantern
            // "$type": "validation": the messages per field.
            LanternsRenameResult.BadRequest { ValidationProblemDetails: { } validation }
                => string.Join(" ", validation.Errors.Values.SelectMany(messages => messages)),
            // "$type": "problem".
            LanternsRenameResult.BadRequest { ProblemDetails: { } problem } => problem.Title ?? "Refused",
            LanternsRenameResult.BadRequest => "Refused",                                  // a 400 without a body
            // Also a problem without "$type", or with a value the key does not list.
            LanternsRenameResult.Unexpected unexpected => $"HTTP {unexpected.Status}",
            _ => throw new InvalidOperationException(),
        };
    // docs:end problem-kinds

    // docs:begin untold-errors
    // Without the key the arm is BadRequest(ProblemDetails? Value): the errors of a validation
    // problem are an extension member. A plain problem has none, and may have no Extensions at all.
    public static IReadOnlyDictionary<string, string[]>? ErrorsOf(ProblemDetails? problem)
        => problem?.Extensions?.TryGetValue("errors", out var errors) == true
            && errors.ValueKind == System.Text.Json.JsonValueKind.Object
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(errors)
                : null;
    // docs:end untold-errors
}
