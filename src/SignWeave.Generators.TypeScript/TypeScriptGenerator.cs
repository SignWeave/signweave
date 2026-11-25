using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Public entry for the TypeScript adapter. Takes a SignWeave IR
/// <see cref="Model"/> and emits the full set of generated TypeScript files: schema.ts;
/// rest-client.ts, runtime/http-adapter.ts and runtime/http-client.ts when the model has REST
/// clients; hub-client.ts when it has hubs.
/// </summary>
public static class TypeScriptGenerator
{
    public static IReadOnlyList<EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        var files = new List<EmittedFile>();
        files.Add(SchemaEmitter.Emit(model, options));
        // Only with a REST client: rest-client.ts would be imports and helpers that nothing
        // uses, and the runtime files are the HTTP adapter of that file alone (#224, ADR 0024).
        if (model.Rest.Count > 0)
            files.AddRange(RestClientEmitter.Emit(model, options));
        // Only with hubs: hub-client.ts imports @microsoft/signalr, which a REST-only consumer
        // doesn't install (#71, ADR 0024).
        if (model.Hubs.Count > 0)
            files.Add(HubClientEmitter.Emit(model, options));
        // The entry point over both (#88, ADR 0037); it imports what the files above export.
        if (ClientEntry.Has(model))
            files.Add(ClientEntryEmitter.Emit(model, options));
        return files;
    }
}
