using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Public entry for the TypeScript adapter. Takes a SignWeave IR
/// <see cref="Model"/> and emits the full set of generated TypeScript files
/// (schema.ts, rest-client.ts, runtime/http-adapter.ts, runtime/http-client.ts, and hub-client.ts
/// when the model has hubs).
/// </summary>
public static class TypeScriptGenerator
{
    public static IReadOnlyList<EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        var files = new List<EmittedFile>();
        files.Add(SchemaEmitter.Emit(model, options));
        files.AddRange(RestClientEmitter.Emit(model, options));
        // Only with hubs: hub-client.ts imports @microsoft/signalr, which a REST-only consumer
        // doesn't install (#71, ADR 0024).
        if (model.Hubs.Count > 0)
            files.Add(HubClientEmitter.Emit(model, options));
        return files;
    }
}
