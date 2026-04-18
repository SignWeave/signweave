using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Public entry for the TypeScript adapter. Takes a SignWeave IR
/// <see cref="Model"/> and emits the full set of generated TypeScript files
/// (schema.ts, rest-client.ts, hub-client.ts, runtime/http-adapter.ts).
/// </summary>
public static class TypeScriptGenerator
{
    public static IReadOnlyList<EmittedFile> Generate(Model model, GeneratorOptions options)
    {
        var files = new List<EmittedFile>();
        files.Add(SchemaEmitter.Emit(model, options));
        files.AddRange(RestClientEmitter.Emit(model, options));
        files.Add(HubClientEmitter.Emit(model, options));
        return files;
    }
}
