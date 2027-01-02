using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.React.Tests.TanStack;

/// <summary>
/// #337: a body the server does not need is an optional member of a mutation's variables, and an
/// optional parameter of a query and its key. The backend is
/// <see cref="InlineBackends.OptionalBodies"/>, the one the .NET and TypeScript tests use.
/// </summary>
public sealed class OptionalBodyTests
{
    private static readonly Lazy<IReadOnlyList<SignWeave.Generators.TypeScript.EmittedFile>> Files = new(() =>
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.OptionalBodies), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Backend",
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return ReactGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    });

    private static string Queries => Files.Value.Single(file => file.RelativePath == "queries.ts").Contents;

    [Fact]
    public void The_Body_Is_An_Optional_Member_Of_The_Variables()
    {
        Assert.Contains("export interface LanternsPokeVariables {\n    id: number;\n    body?: LanternDraft | null | undefined;\n}\n", Queries, StringComparison.Ordinal);
        Assert.Contains("(variables: LanternsPokeVariables) => ok$(rest$.lanterns.poke(variables.id, variables.body))", Queries, StringComparison.Ordinal);
        // By name it is optional also where the method has a required parameter behind it.
        Assert.Contains("    filter: Filter;\n    body?: LanternDraft | null | undefined;\n    count: number;\n", Queries, StringComparison.Ordinal);
        Assert.Contains("export interface LanternsStrictVariables {\n    body: LanternDraft;\n}\n", Queries, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Query_And_Its_Key_Take_The_Body_As_The_Method_Does()
    {
        Assert.Contains("    find: (body?: LanternDraft | null) => [\"backend\", \"lanterns\", \"find\", { body }] as const,", Queries, StringComparison.Ordinal);
        Assert.Contains("    seek: (body: LanternDraft | null | undefined, params: LanternsSeekParams) => [\"backend\", \"lanterns\", \"seek\", { body, count: params?.count }] as const,", Queries, StringComparison.Ordinal);
        Assert.Contains("find: (body?: LanternDraft | null) => query$(", Queries, StringComparison.Ordinal);
        Assert.Contains("seek: (body: LanternDraft | null | undefined, params: LanternsSeekParams) => {", Queries, StringComparison.Ordinal);
    }

    private const string Component = """
        import { useMutation, useQuery } from "@tanstack/react-query";
        import { useBackendQueries } from "./client";

        export function useLanterns(): void {
            const q = useBackendQueries();
            const poke = useMutation(q.lanterns.mutations.poke());
            const order = useMutation(q.lanterns.mutations.order());
            const strict = useMutation(q.lanterns.mutations.strict());
            const draft = { Name: "Lina", Height: 3 };
            poke.mutate({ id: 1, body: draft });
            poke.mutate({ id: 1 });
            poke.mutate({ id: 1, body: null });
            poke.mutate({ id: 1, body: undefined });
            order.mutate({ id: 1, filter: {}, count: 2, key: "k" });
            // @ts-expect-error the server needs this body
            strict.mutate({});
            useQuery(q.lanterns.queries.find());
            useQuery(q.lanterns.queries.find(draft));
            useQuery(q.lanterns.queries.seek(null, { count: 2 }));
            // @ts-expect-error a required parameter follows the body
            q.lanterns.queries.seek({ count: 2 });
            void q.lanterns.keys.find();
        }
        """;

    [TypeScriptFact]
    public void The_Client_And_A_Component_Type_Check()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)).Append(("component.ts", Component)));
}
