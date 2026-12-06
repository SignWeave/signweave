using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using SignWeave.Tests.TanStack;
using Xunit;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.Vue.Tests.TanStack;

/// <summary>
/// #296, ADR 0041: <c>tanstackQuery: true</c> adds <c>queries.ts</c> with the TanStack Query
/// building blocks, exported from <c>client.ts</c>; without it nothing changes.
/// </summary>
public sealed class TanStackQueryTests
{
    private static IReadOnlyList<TsFile> Generate(Sample sample, bool tanstackQuery)
        => VueGenerator.Generate(sample.Extract("vue"), new GeneratorOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            TanStackQuery = tanstackQuery,
        });

    private static IReadOnlyList<TsFile> GenerateCases()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(TanStackQueryCases.Backend), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return VueGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    }

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task Queries_Match_Their_Snapshots(string backend)
        => Snapshots.MatchFilesAsync(backend + ".TanStackQuery", Generate(Sample.Named(backend), tanstackQuery: true)
            .Where(file => file.RelativePath == "queries.ts")
            .Select(file => (file.RelativePath, file.Contents)));

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Option_Adds_Queries_And_One_Export_And_Changes_Nothing_Else(string backend)
    {
        var sample = Sample.Named(backend);
        var without = Generate(sample, tanstackQuery: false);
        var with = Generate(sample, tanstackQuery: true);

        // Without the option: what the target generated before (its snapshots are the other tests').
        Assert.DoesNotContain(without, file => file.RelativePath == "queries.ts");
        Assert.DoesNotContain(without, file => file.Contents.Contains("queries", StringComparison.Ordinal) && file.RelativePath == "client.ts");

        Assert.Equal(
            without.Where(file => file.RelativePath != "client.ts").Select(file => (file.RelativePath, file.Contents)),
            with.Where(file => file.RelativePath is not "client.ts" and not "queries.ts").Select(file => (file.RelativePath, file.Contents)));
        var client = without.Single(file => file.RelativePath == "client.ts").Contents;
        var exported = with.Single(file => file.RelativePath == "client.ts").Contents;
        const string Export = "\n// The TanStack Query building blocks (tanstackQuery: true, ADR 0041).\nexport * from \"./queries\";\n";
        Assert.Equal(client, exported.Replace(Export, "", StringComparison.Ordinal));
        Assert.Contains("@tanstack/vue-query", with.Single(file => file.RelativePath == "queries.ts").Contents);
        Assert.DoesNotContain(with.Where(file => file.RelativePath != "queries.ts"), file => file.Contents.Contains("@tanstack", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Backend_Without_Rest_Gets_No_Queries()
    {
        var model = Sample.Backend.Extract("vue") with { Rest = [] };
        var files = VueGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });

        Assert.DoesNotContain(files, file => file.RelativePath == "queries.ts");
        Assert.DoesNotContain(files, file => file.Contents.Contains("./queries", StringComparison.Ordinal));
    }

    [Fact]
    public void The_Output_Is_Deterministic_With_Lf_Line_Endings()
    {
        var first = Generate(Sample.Backend, tanstackQuery: true);
        var second = Generate(Sample.Backend, tanstackQuery: true);

        Assert.Equal(first.Select(file => (file.RelativePath, file.Contents)), second.Select(file => (file.RelativePath, file.Contents)));
        Assert.DoesNotContain("\r", first.Single(file => file.RelativePath == "queries.ts").Contents, StringComparison.Ordinal);
    }

    [TypeScriptTheory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Output_Type_Checks(string backend)
        => TypeScriptCheck.AssertTypeChecks(Generate(Sample.Named(backend), tanstackQuery: true).Select(file => (file.RelativePath, file.Contents)));

    [ESLintTheory]
    [InlineData("SampleBackend", false)]
    [InlineData("SampleBackend", true)]
    [InlineData("SampleAuthBackend", false)]
    [InlineData("SampleAuthBackend", true)]
    public void The_Output_Passes_ESLint_Strict(string backend, bool tanstackQuery)
        => TypeScriptCheck.AssertPassesESLint(Generate(Sample.Named(backend), tanstackQuery).Select(file => (file.RelativePath, file.Contents)));

    [ESLintFact]
    public void The_Unmodified_Preset_Reports_Only_The_Documented_Exceptions()
    {
        // #336: without the exceptions, the preset reports schema.ts's CashPayment {} and the two
        // overloads of each REST wrapper (ADR 0037, decision 8), once each, and nothing else. The
        // hub wrappers' overloads have different return types, which unified-signatures never reports.
        var files = Generate(Sample.Backend, tanstackQuery: true);
        var restWrappers = files.Select(file => file.RelativePath)
            .Where(path => path.StartsWith("composables/use", StringComparison.Ordinal) && path.EndsWith("Client.ts", StringComparison.Ordinal) && path != "composables/useSampleBackendClient.ts")
            .ToList();
        Assert.Equal(5, restWrappers.Count);

        var findings = TypeScriptCheck.ESLintFindings(files.Select(file => (file.RelativePath, file.Contents)));

        Assert.Equal(
            restWrappers.Select(path => (path, "@typescript-eslint/unified-signatures")).Append(("schema.ts", "@typescript-eslint/no-empty-object-type")).Order(),
            findings.Select(finding => (finding.File, finding.Rule!)).Order());
    }
    [ESLintFact]
    public void The_Output_With_A_Mutation_Without_Parameters_Passes_ESLint_Strict()
    {
        // #336: the cases have one (clear), which the sample backends' output may lack.
        var files = GenerateCases();
        Assert.Contains(", () => ok$(rest$.items.clear())),", files.Single(file => file.RelativePath == "queries.ts").Contents, StringComparison.Ordinal);
        // Written without a parameter, not hidden by the check's exception for names with a leading underscore.
        Assert.DoesNotContain("_variables", files.Single(file => file.RelativePath == "queries.ts").Contents, StringComparison.Ordinal);
        TypeScriptCheck.AssertPassesESLint(files.Select(file => (file.RelativePath, file.Contents)));
    }

    [TypeScriptFact]
    public void Data_Error_Variables_Keys_And_Names_Are_Typed()
        => TypeScriptCheck.AssertTypeChecks(
            [.. GenerateCases().Select(file => (file.RelativePath, file.Contents)), ("types.ts", TanStackQueryCases.TypeTests(TanStackQueryCases.Framework.Vue)), ("component.ts", VueComponent)]);

    [TypeScriptFact]
    public void A_Real_Query_Client_Runs_The_Queries_And_Mutations()
    {
        var output = TypeScriptCheck.Run(
            [.. GenerateCases().Select(file => (file.RelativePath, file.Contents)), ("main.ts", TanStackQueryCases.RuntimeScript(TanStackQueryCases.Framework.Vue))],
            "main.ts");

        Assert.Equal(TanStackQueryCases.RuntimeOutput, output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The composable and the forms a component uses (ADR 0041, 8): a getter keeps the query
    /// reactive and keeps the type of a <c>select</c> of its own.
    /// </summary>
    private const string VueComponent = """
        import { useMutation, useQuery, useQueryClient } from "@tanstack/vue-query";
        import { computed, ref } from "vue";
        import { useBackendQueries, type ApiError } from "./client";
        import type { Item } from "./schema";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        export function setup(props: { id: number }) {
            const q = useBackendQueries();
            const item = useQuery(() => q.items.queries.get(props.id, null));
            assert<Equal<typeof item.data.value, Item | undefined>>();
            assert<Equal<typeof item.error.value, ApiError | null>>();
            const name = useQuery(() => ({ ...q.items.queries.get(props.id, null), select: (value: Item) => value.name }));
            assert<Equal<typeof name.data.value, string | undefined>>();
            const page = ref(1);
            const list = useQuery(() => q.items.queries.list(page.value));
            assert<Equal<typeof list.data.value, Item[] | undefined>>();
            const enabled = useQuery(() => ({ ...q.items.queries.get(props.id, null), enabled: props.id > 0 }));
            void [enabled, computed(() => list.data.value?.length)];
            const queryClient = useQueryClient();
            const create = useMutation({
                ...q.items.mutations.create(),
                onSuccess: () => queryClient.invalidateQueries({ queryKey: q.items.keys.all() }),
            });
            create.mutate({ body: { note: "n" } });
            assert<Equal<typeof create.error.value, ApiError | null>>();
        }
        """;
}
