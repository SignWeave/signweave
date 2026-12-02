using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

// Linked into the tests of the Vue and React generators, which hold their wrappers to it.
namespace SignWeave.Tests.Backends;

/// <summary>
/// #270: the cases of <c>MethodNameMatrixTests</c>. For every word a member of a generated client
/// could be called, as the name of an action, a hub method, a receiver event, a controller and a
/// hub, the generated client compiles. Such a name is no type's name: TypeScript allows a reserved
/// word as a member's name, but reads some words in an interface as something else (<c>new</c> is
/// a construct signature), and a name can be one the client object has already (a hub method
/// <c>OnGot</c> next to the subscription <c>onGot</c> of the event <c>Got</c>). tsc is the judge:
/// each case is a program of its own.
/// </summary>
internal static class MethodNameMatrix
{
    /// <summary>
    /// The words of <see cref="TypeNameMatrix.Keywords"/>, and the names an object has from its
    /// prototype or that a runtime reads on it.
    /// </summary>
    internal static readonly string[] Words =
    [
        .. TypeNameMatrix.Keywords,
        "__proto__", "prototype", "toString", "valueOf", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "toLocaleString",
        "then", "length", "name", "call", "apply", "bind", "caller",
        // What the generated objects have themselves (#287): the entry point, a SharedHub, an
        // HTTP adapter, a hub client's subscriptions and what the generated methods use.
        "adapter", "rest", "hubs", "stop", "client", "connection", "state", "error", "connectionId", "start", "restart",
        "onStateChanged", "request", "handler", "operation", "options", "response", "unsubscribe",
        // The URL of an operation (#272): its member's url, and what builds it.
        "url", "operationUrl", "queryString", "target", "methods",
    ];

    /// <summary>A backend with one controller and one hub, whose names the cases change in the model.</summary>
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public record Item(int A);

        [ApiController, Route("api/m")]
        public class MController : ControllerBase
        {
            [HttpGet("a/{id}")] public Item A(int id, [FromQuery] string? q) => new(id);
            [HttpPost("b")] public Item B(Item item) => item;
        }

        public interface IEvents { Task Got(Item item); Task Other(int a); }

        public class MHub : Hub<IEvents>
        {
            public Task<Item> Echo(Item item) => Task.FromResult(item);
            public Task Ping(int a) => Task.CompletedTask;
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

    internal static Model Action(string name)
        => Base.Value with { Rest = [.. Base.Value.Rest.Select(r => r with { Operations = [.. r.Operations.Select(o => o.Name == "A" ? o with { Name = name } : o)] })] };

    /// <summary>The model with the query parameter of action A called <paramref name="name"/>: a parameter of its method and of its url (#272).</summary>
    internal static Model QueryParameter(string name)
        => Base.Value with
        {
            Rest = [.. Base.Value.Rest.Select(r => r with
            {
                Operations = [.. r.Operations.Select(o => o.Name == "A"
                    ? o with { Parameters = [.. o.Parameters.Select(p => p.Name == "q" ? p with { Name = name } : p)] }
                    : o)],
            })],
        };

    /// <summary>The model with action A a stream called <paramref name="name"/>: a member that has url only (#272).</summary>
    internal static Model Stream(string name)
        => Base.Value with
        {
            Rest = [.. Base.Value.Rest.Select(r => r with
            {
                Operations = [.. r.Operations.Select(o => o.Name == "A" ? o with { Name = name, IsStreaming = true, Responses = [] } : o)],
            })],
        };

    internal static Model HubMethod(string name)
        => Base.Value with { Hubs = [.. Base.Value.Hubs.Select(h => h with { ServerMethods = [.. h.ServerMethods.Select(m => m.Name == "Echo" ? m with { Name = name } : m)] })] };

    /// <summary>The model with a second action, <paramref name="action"/>, called <paramref name="name"/>.</summary>
    private static Model Pair(Model model, string action, string name)
        => model with { Rest = [.. model.Rest.Select(r => r with { Operations = [.. r.Operations.Select(o => o.Name == action ? o with { Name = name } : o)] })] };

    /// <summary>The model with both hub methods renamed.</summary>
    private static Model HubMethods(string first, string second)
        => Base.Value with
        {
            Hubs = [.. Base.Value.Hubs.Select(h => h with
            {
                ServerMethods = [.. h.ServerMethods.Select(m => m.Name == "Echo" ? m with { Name = first } : m.Name == "Ping" ? m with { Name = second } : m)],
            })],
        };

    internal static Model Event(string name)
        => Base.Value with { Hubs = [.. Base.Value.Hubs.Select(h => h with { ReceiverMethods = [.. h.ReceiverMethods.Select(m => m.Name == "Got" ? m with { Name = name } : m)] })] };

    internal static Model Controller(string name)
        => Base.Value with { Rest = [.. Base.Value.Rest.Select(r => r with { Name = name })] };

    internal static Model Hub(string name)
        => Base.Value with { Hubs = [.. Base.Value.Hubs.Select(h => h with { Name = name })] };

    private static string Capitalised(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    /// <summary>
    /// Every word in every position. A controller and a hub are classes, so their names are
    /// capitalised as C# has them (<c>NewController</c>); the entry point's member is the word.
    /// </summary>
    internal static IEnumerable<(string Case, Model Model)> Cases(IEnumerable<string> words)
    {
        foreach (var word in words)
        {
            yield return ($"action-{word}", Action(word));
            yield return ($"query-parameter-{word}", QueryParameter(word));
            yield return ($"stream-{word}", Stream(word));
            yield return ($"hub-method-{word}", HubMethod(word));
            yield return ($"event-{word}", Event(word));
            yield return ($"controller-{word}", Controller(word.StartsWith('_') ? word : Capitalised(word)));
            yield return ($"hub-{word}", Hub(word.StartsWith('_') ? word : Capitalised(word)));
        }

        // A name next to its underscore variant (#287): the renamed member must not take the
        // name the other one has already.
        foreach (var word in words)
        {
            yield return ($"actions-{word}-{word}_", Pair(Action(word), "B", word + "_"));
            yield return ($"hub-methods-{word}-{word}_", HubMethods(word, word + "_"));
        }

        // A name the client object has already: the subscription of an event.
        yield return ("hub-method-OnGot", HubMethod("OnGot"));
        yield return ("hub-method-onOther", HubMethod("onOther"));
    }

    /// <summary>The cases that do not compile, one line each; empty when all do.</summary>
    internal static List<string> Failures(IEnumerable<(string Case, Model Model)> cases, Func<Model, IEnumerable<(string RelativePath, string Contents)>> generate)
    {
        // A folder per case, numbered: a file system without case would merge two.
        var all = cases.Select((c, i) => (c.Case, Folder: $"{i:D4}", c.Model)).ToList();
        var failing = TypeScriptCheck.FailingFolders(all.SelectMany(c => generate(c.Model).Select(f => ($"{c.Folder}/{f.RelativePath}", f.Contents))));
        return all.Where(c => failing.ContainsKey(c.Folder)).Select(c => $"{c.Case}: {failing[c.Folder]}").ToList();
    }
}
