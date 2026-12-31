using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using SignWeave.Tests.TanStack;
using Xunit;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.React.Tests.TanStack;

/// <summary>
/// #296, ADR 0041: <c>tanstackQuery: true</c> adds <c>queries.ts</c> with the TanStack Query
/// building blocks, exported from <c>client.ts</c>; without it nothing changes.
/// </summary>
public sealed class TanStackQueryTests
{
    private static IReadOnlyList<TsFile> Generate(Sample sample, bool tanstackQuery)
        => ReactGenerator.Generate(sample.Extract("react"), new GeneratorOptions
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
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return ReactGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    }

    private static IReadOnlyList<TsFile> GenerateNavigation()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(TanStackQueryCases.NavigationBackend), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Backend",
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return ReactGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true });
    }

    [Fact]
    public void A_Get_That_Answers_Only_With_Navigations_Has_No_Query()
    {
        // #335: it is a mutation; a success beside it and [ClientQuery] keep the query.
        var queries = GenerateNavigation().Single(file => file.RelativePath == "queries.ts").Contents;

        Assert.Equal(["explicit", "lantern"], TanStackQueryCases.KioskEntries(queries, "queries"));
        Assert.Equal(["annotated", "enter", "handoff", "leave"], TanStackQueryCases.KioskEntries(queries, "mutations"));
        Assert.DoesNotContain("handoff: (", queries[..queries.IndexOf("export function create", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Output_With_Navigations_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(GenerateNavigation().Select(file => (file.RelativePath, file.Contents)));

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

        Assert.DoesNotContain(without, file => file.RelativePath == "queries.ts");
        Assert.Equal(
            without.Where(file => file.RelativePath != "client.ts").Select(file => (file.RelativePath, file.Contents)),
            with.Where(file => file.RelativePath is not "client.ts" and not "queries.ts").Select(file => (file.RelativePath, file.Contents)));
        var client = without.Single(file => file.RelativePath == "client.ts").Contents;
        var exported = with.Single(file => file.RelativePath == "client.ts").Contents;
        const string Export = "\n// The TanStack Query building blocks (tanstackQuery: true, ADR 0041).\nexport * from \"./queries\";\n";
        Assert.Equal(client, exported.Replace(Export, "", StringComparison.Ordinal));
        Assert.Contains("@tanstack/react-query", with.Single(file => file.RelativePath == "queries.ts").Contents);
        Assert.DoesNotContain(with.Where(file => file.RelativePath != "queries.ts"), file => file.Contents.Contains("@tanstack", StringComparison.Ordinal));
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
        // #336: without the exceptions, the preset reports schema.ts's CashPayment {}, the two
        // overloads of each REST wrapper (ADR 0037, decision 8) and those of the entry point
        // (#360), once each, and nothing else. The hub wrappers' overloads have different return
        // types, which unified-signatures never reports.
        var files = Generate(Sample.Backend, tanstackQuery: true);
        var restWrappers = files.Select(file => file.RelativePath)
            .Where(path => path.StartsWith("hooks/use", StringComparison.Ordinal) && path.EndsWith("Client.ts", StringComparison.Ordinal) && path != "hooks/useSampleBackendClient.ts")
            .ToList();
        Assert.Equal(5, restWrappers.Count);

        var findings = TypeScriptCheck.ESLintFindings(files.Select(file => (file.RelativePath, file.Contents)));

        Assert.Equal(
            restWrappers.Append("client.ts").Select(path => (path, "@typescript-eslint/unified-signatures")).Append(("schema.ts", "@typescript-eslint/no-empty-object-type")).Order(),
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
            [.. GenerateCases().Select(file => (file.RelativePath, file.Contents)), ("types.ts", TanStackQueryCases.TypeTests(TanStackQueryCases.Framework.React)), ("component.ts", ReactComponent)]);

    [TypeScriptFact]
    public void The_Error_Type_Follows_A_Registered_Default_Error()
        => TypeScriptCheck.AssertTypeChecks(
            [.. GenerateCases().Select(file => (file.RelativePath, file.Contents)), ("registered.ts", TanStackQueryCases.RegisteredErrorTypeTests(TanStackQueryCases.Framework.React))]);

    [TypeScriptFact]
    public void A_Real_Query_Client_Runs_The_Queries_And_Mutations()
    {
        var output = TypeScriptCheck.Run(
            [.. GenerateCases().Select(file => (file.RelativePath, file.Contents)), ("main.ts", TanStackQueryCases.RuntimeScript(TanStackQueryCases.Framework.React))],
            "main.ts");

        Assert.Equal(TanStackQueryCases.RuntimeOutput, output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The hook and the forms a component uses (ADR 0041).</summary>
    private const string ReactComponent = """
        import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
        import { useBackendQueries } from "./client";
        import type { Item } from "./schema";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        export function ItemView(props: { id: number }) {
            const q = useBackendQueries();
            const item = useQuery(q.items.queries.get(props.id, { tenant: null }));
            assert<Equal<typeof item.data, Item | undefined>>();
            assert<Equal<typeof item.error, Error | null>>();
            const name = useQuery({ ...q.items.queries.get(props.id, { tenant: null }), select: (value) => value.name });
            assert<Equal<typeof name.data, string | undefined>>();
            const queryClient = useQueryClient();
            const create = useMutation({
                ...q.items.mutations.create(),
                onSuccess: () => queryClient.invalidateQueries({ queryKey: q.items.keys.all() }),
            });
            assert<Equal<typeof create.error, Error | null>>();
            return () => create.mutate({ body: { note: "n" } });
        }
        """;
}
