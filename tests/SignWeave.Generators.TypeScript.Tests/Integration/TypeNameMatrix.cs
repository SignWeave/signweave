using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

// Linked into the tests of the Vue and React generators, which hold their wrappers to it.
namespace SignWeave.Tests.Backends;

/// <summary>
/// #243: the cases of <c>TypeNameMatrixTests</c>. For every word a type could be called, as a
/// record, an integer enum (a const and a type alias) and a string enum (a type alias), the
/// generator refuses the name exactly where the generated client would not compile. The type
/// stands in every position a client names it: a parameter, a body, a result, a type argument, an
/// array and a list element, a property, a query value, a hub method's parameter and result and an
/// event's argument. A name the client's own code uses as a global (<c>Promise</c>,
/// <c>String</c>) is no reason to refuse: the client imports such a type under an alias. tsc is
/// the judge: each case is a program of its own.
/// </summary>
internal static class TypeNameMatrix
{
    /// <summary>The words of ECMAScript and TypeScript, reserved or contextual, and the built-in types.</summary>
    internal static readonly string[] Keywords =
    [
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export",
        "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null", "return", "super",
        "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
        "implements", "interface", "let", "package", "private", "protected", "public", "static", "yield", "await",
        "abstract", "accessor", "any", "as", "asserts", "async", "bigint", "boolean", "constructor", "declare", "from", "get", "global",
        "infer", "intrinsic", "is", "keyof", "module", "namespace", "never", "number", "object", "of", "out", "override", "readonly",
        "require", "satisfies", "set", "string", "symbol", "type", "undefined", "unique", "unknown", "using", "arguments", "eval",
    ];

    /// <summary>Globals of JavaScript, the DOM and TypeScript's library, among them every one the generated clients use.</summary>
    internal static readonly string[] Globals =
    [
        "Promise", "String", "JSON", "FormData", "Blob", "Map", "ReadonlyMap", "Error", "Number", "Boolean", "Object", "Array", "Record",
        "Date", "Response", "Request", "Headers", "URL", "URLSearchParams", "AbortSignal", "File", "Uint8Array", "Set", "Symbol",
        "Function", "RegExp", "Math", "Partial", "Readonly", "Iterable", "Awaited", "Exclude", "Pick", "Omit", "NonNullable",
        "ReturnType", "Parameters", "Element", "Event", "Node", "Document", "Location", "Window", "encodeURIComponent",
        // The interfaces of the arms, which rest-client.ts imports from the runtime (#292).
        "ApiResponse", "ApiResponseOptionalBody", "ApiResponseNoBody", "ApiResponseWithKind", "ApiResponseWithoutKind",
        "ApiResponseNullWithoutKind", "UnexpectedResponse",
    ];

    /// <summary>A backend whose three types <c>Zr</c>, <c>Zi</c> and <c>Zs</c> are renamed in the model, one per case.</summary>
    private const string Source = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public record Zr(int A);
        public enum Zi { One, Two }
        [JsonConverter(typeof(JsonStringEnumConverter))] public enum Zs { One, Two }
        public record Page<T>(List<T> Items, T First);
        public record Holder(Zr R, Zi I, Zs S, Zr[] Rs, List<Zi> Is, Page<Zs> P);

        [ApiController, Route("api/m")]
        public class MController : ControllerBase
        {
            [HttpPost("r")] public Zr R(Zr x) => x;
            [HttpPost("h")] public Holder H(Holder h) => h;
            [HttpGet("p")] public Page<Zr> P([FromQuery] Zi i, [FromQuery] Zs s) => default!;
            [HttpGet("l")] public List<Zi> L() => [];
            [HttpGet("e/{s}")] public Zs[] E(Zs s) => [];
            [HttpPost("pi")] public Page<Zi> PI(Page<Zs> p) => default!;
        }

        public interface IEvents { Task Got(Zr r, Zi i, Zs s); }

        public class MHub : Hub<IEvents>
        {
            public Task<Zr> Echo(Zr r, Zi i, Zs s) => Task.FromResult(r);
            public Task<Page<Zi>> Paged(List<Zs> s) => default!;
        }
        """;

    private static readonly Lazy<Model> Base = new(() => SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Source), new ExtractionOptions
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Backend",
        Target = "typescript",
        Config = TestConfig.WithoutValidationArm(),
    }).Model);

    /// <summary>The model with the type of <paramref name="id"/> called <paramref name="name"/>.</summary>
    internal static Model Renamed(string id, string name)
        => Base.Value with { Types = [.. Base.Value.Types.Select(t => t.Id.Value == id ? t with { Name = name } : t)] };

    /// <summary>Whether the generator refuses the model's names, as extraction does after the filters.</summary>
    internal static bool Refused(Model model, string adapter = "typescript")
    {
        try
        {
            NameCollisionValidator.Validate(adapter, adapter, model.Types, [.. model.Rest.Select(r => (r.Name, r))], [.. model.Hubs.Select(h => (h.Name, h))]);
            return false;
        }
        catch (ExtractionException)
        {
            return true;
        }
    }

    internal static IEnumerable<(string Case, Model Model)> Cases(IEnumerable<string> words)
    {
        foreach (var word in words)
        {
            yield return ($"record-{word}", Renamed("Backend.Zr", word));
            yield return ($"int-{word}", Renamed("Backend.Zi", word));
            yield return ($"str-{word}", Renamed("Backend.Zs", word));
        }
    }

    /// <summary>The cases whose refusal and whose compilation disagree, one line each; empty when they agree.</summary>
    internal static List<string> Disagreements(IEnumerable<(string Case, Model Model)> cases, Func<Model, IEnumerable<(string RelativePath, string Contents)>> generate)
    {
        // A folder per case, numbered: a file system without case (String, string) would merge two.
        var all = cases.Select((c, i) => (c.Case, Folder: $"{i:D4}", c.Model, Refused: Refused(c.Model))).ToList();
        var failing = TypeScriptCheck.FailingFolders(all.SelectMany(c => generate(c.Model).Select(f => ($"{c.Folder}/{f.RelativePath}", f.Contents))));
        return all
            .Where(c => c.Refused != failing.ContainsKey(c.Folder))
            .Select(c => c.Refused ? $"{c.Case}: refused, but compiles" : $"{c.Case}: accepted, but {failing[c.Folder]}")
            .ToList();
    }

}
