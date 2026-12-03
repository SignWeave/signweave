using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #293, ADR 0042, for the TypeScript family: <c>[JsonDerivedType]</c> without
/// <c>[JsonPolymorphic]</c> is a union with <c>$type</c>; an integer discriminator is a number;
/// a variant without one is an arm whose discriminator is missing. What the serializer does is
/// pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class DerivedTypeRoundTripTests
{
    private const string Backend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [JsonDerivedType(typeof(Cat), "cat")]
        [JsonDerivedType(typeof(Dog), 2)]
        [JsonDerivedType(typeof(Car))]
        public class Animal { public string Name { get; set; } = ""; }
        public sealed class Cat : Animal { public int Lives { get; set; } }
        public sealed class Dog : Animal { public bool Good { get; set; } }
        public sealed class Car : Animal { public int Wheels { get; set; } }

        [ApiController, Route("api/animals")]
        public class AnimalsController : ControllerBase
        {
            [HttpGet] public Animal[] List() =>
                [new Cat { Name = "a", Lives = 9 }, new Dog { Name = "b", Good = true }, new Car { Name = "c", Wheels = 4 }, new Animal { Name = "d" }];

            [HttpPost] public string[] Echo(Animal[] animals) => animals.Select(a => a switch
            {
                Cat c => $"Cat {c.Name} {c.Lives}",
                Dog d => $"Dog {d.Name} {d.Good}",
                _ => $"{a.GetType().Name} {a.Name}",
            }).ToArray();
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    [Fact]
    public void Each_Kind_Of_Discriminator_Is_An_Arm()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains(
            "export type Animal =\n"
            + "    ({ $type: \"cat\" } & Cat)\n"
            + "    | ({ $type: 2 } & Dog)\n"
            + "    | ({ $type?: undefined } & Car)\n"
            + "    | ({ $type?: undefined } & { name: string });\n",
            schema,
            StringComparison.Ordinal);
        // The server reads a value without a discriminator as the base: what the client sends is
        // a variant with a discriminator, or the base.
        Assert.Contains(
            "export type AnimalInput =\n"
            + "    ({ $type: \"cat\" } & CatInput)\n"
            + "    | ({ $type: 2 } & DogInput)\n"
            + "    | ({ $type?: undefined } & { name?: string });\n",
            schema,
            StringComparison.Ordinal);
    }

    private const string Script = """
        import { createAnimalsClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";
        import type { Animal, AnimalInput } from "./schema";

        function describe(animal: Animal): string {
            switch (animal.$type) {
                case "cat": return `Cat ${animal.name} ${animal.lives}`;
                case 2: return `Dog ${animal.name} ${animal.good}`;
                default: return `none ${animal.name}`;
            }
        }

        async function main(): Promise<void> {
            const animals = createAnimalsClient(adapter);
            const listed = await ok(animals.list());
            console.log("RESULT " + JSON.stringify(listed.map(describe)));
            console.log("RESULT " + JSON.stringify(await ok(animals.echo([
                { $type: "cat", name: "w", lives: 3 }, { $type: 2, name: "x", good: false }, { name: "z" },
            ]))));
            // @ts-expect-error The server would read a car as an animal: the request shape has no car.
            const car: AnimalInput = { name: "y", wheels: 1 };
            void car;
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Reads_And_Sends_What_The_Backend_Writes_And_Reads()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(
            [
                """["Cat a 9","Dog b true","none c","none d"]""",
                """["Cat w 3","Dog x False","Animal z"]""",
            ],
            results.Select(r => r.GetRawText()));
    }

    // A base that lists itself, with and without [JsonPolymorphic], and a generic base. What the
    // serializer does with them is pinned by the .NET generator's test of the same name.
    private const string SelfAndGenericBackend = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services) => services.AddControllers();
        }

        [JsonDerivedType(typeof(Node), "node")]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public class Node { public int Id { get; set; } }
        public sealed class Leaf : Node { public int V { get; set; } }

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Tree), "tree")]
        [JsonDerivedType(typeof(Branch), "branch")]
        public class Tree { public int Id { get; set; } }
        public sealed class Branch : Tree { public int V { get; set; } }

        [JsonDerivedType(typeof(IntBox), "int")]
        public class Box<T> { public required T Value { get; set; } }
        public sealed class IntBox : Box<int> { public int Extra { get; set; } }

        [JsonDerivedType(typeof(Wrap<int>), "wi")]
        [JsonDerivedType(typeof(Wrap<string>), "ws")]
        public class Thing { public int Id { get; set; } }
        public sealed class Wrap<T> : Thing { public T? Inner { get; set; } }

        [JsonDerivedType(typeof(Abs), "abs")]
        [JsonDerivedType(typeof(AbsLeaf), "leaf")]
        public abstract class Abs { public int Id { get; set; } }
        public sealed class AbsLeaf : Abs { public int V { get; set; } }

        [ApiController, Route("api/nodes")]
        public class NodesController : ControllerBase
        {
            [HttpGet("thing")] public Thing GetThing() => new Wrap<int> { Id = 1, Inner = 5 };
            [HttpPost("thing")] public string[] PostThing(Thing thing) => [$"{thing.GetType().Name} {thing.Id}"];
            // Not called: the serializer refuses every value of the type.
            [HttpGet("abs")] public Abs[] GetAbs() => [new AbsLeaf { Id = 1, V = 2 }];
            [HttpGet] public Node[] List() => [new Node { Id = 1 }, new Leaf { Id = 2, V = 3 }];
            [HttpPost] public string[] Echo(Node[] nodes) => nodes.Select(n => n is Leaf l ? $"Leaf {l.Id} {l.V}" : $"{n.GetType().Name} {n.Id}").ToArray();
            [HttpGet("trees")] public Tree[] Trees() => [new Tree { Id = 1 }, new Branch { Id = 2, V = 3 }];
            [HttpPost("trees")] public string[] EchoTrees(Tree[] trees) => trees.Select(t => t is Branch b ? $"Branch {b.Id} {b.V}" : $"{t.GetType().Name} {t.Id}").ToArray();
            [HttpGet("box")] public Box<int> GetBox() => new IntBox { Value = 4, Extra = 5 };
            [HttpPost("box")] public string[] PostBox(Box<int> box) => [$"{box.GetType().Name} {box.Value}"];
        }
        """;

    private const string SelfAndGenericScript = """
        import { createNodesClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";
        import type { Box, Node, Thing, Tree } from "./schema";

        async function main(): Promise<void> {
            const nodes = createNodesClient(adapter);
            const listed: Node[] = await ok(nodes.list());
            console.log("RESULT " + JSON.stringify(listed));
            console.log("RESULT " + JSON.stringify(await ok(nodes.echo([{ $type: "node", id: 1 }, { $type: "leaf", id: 2, v: 3 }]))));
            const trees: Tree[] = await ok(nodes.trees());
            console.log("RESULT " + JSON.stringify(trees));
            console.log("RESULT " + JSON.stringify(await ok(nodes.echoTrees([{ $type: "tree", id: 1 }, { $type: "branch", id: 2, v: 3 }]))));
            const box: Box<number> = await ok(nodes.getBox());
            console.log("RESULT " + JSON.stringify(box));
            console.log("RESULT " + JSON.stringify(await ok(nodes.postBox({ value: 6 }))));
            const thing: Thing = await ok(nodes.getThing());
            console.log("RESULT " + JSON.stringify(thing));
            console.log("RESULT " + JSON.stringify(await ok(nodes.postThing({ id: 6 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Base_That_Lists_Itself_And_A_Generic_Base_Round_Trip()
    {
        await using var backend = await InlineBackend.HostAsync(SelfAndGenericBackend);
        var files = RecordedRequests.Generate(InlineBackend.Compile(SelfAndGenericBackend));
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents;

        // The base is an arm with its own discriminator; the generic base is a plain record.
        Assert.Contains("export type Node =\n    ({ $type: \"node\" } & { id: number })\n    | ({ $type: \"leaf\" } & Leaf);\n", schema, StringComparison.Ordinal);
        Assert.Contains("export interface Box<T> {\n    value: T;\n}\n", schema, StringComparison.Ordinal);
        // A base that lists a generic derived type is a plain record too, and Wrap<T> is not in the schema.
        Assert.Contains("export interface Thing {\n    id: number;\n}\n", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("Wrap", schema, StringComparison.Ordinal);
        // An abstract base that lists itself has an arm for its derived type only.
        Assert.Contains("({ $type: \"leaf\" } & AbsLeaf)", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("$type: \"abs\"", schema, StringComparison.Ordinal);

        var results = await ReplayedResponses.RoundTripAsync(files, SelfAndGenericScript, backend.Http);

        Assert.Equal(
            [
                """[{"$type":"node","id":1},{"$type":"leaf","v":3,"id":2}]""",
                """["Node 1","Leaf 2 3"]""",
                """[{"$type":"tree","id":1},{"$type":"branch","v":3,"id":2}]""",
                """["Tree 1","Branch 2 3"]""",
                // The derived value arrives with its discriminator and fields; the type has the base's.
                """{"$type":"int","extra":5,"value":4}""",
                """["Box`1 6"]""",
                // The same for a generic derived type: it arrives whole, the type has the base's fields.
                """{"$type":"wi","inner":5,"id":1}""",
                """["Thing 6"]""",
            ],
            results.Select(r => r.GetRawText()));
    }
}
