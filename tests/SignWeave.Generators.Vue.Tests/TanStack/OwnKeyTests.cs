using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using SignWeave.Tests.TanStack;
using Xunit;

namespace SignWeave.Generators.Vue.Tests.TanStack;

/// <summary>#412: "A key of your own" in the TanStack Query guide, with the Vue target (<see cref="OwnKeyCases"/>).</summary>
public sealed class OwnKeyTests
{
    private static readonly TanStackQueryCases.Framework Framework = TanStackQueryCases.Framework.Vue;

    private static IEnumerable<(string RelativePath, string Contents)> Files()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(OwnKeyCases.Backend), new ExtractionOptions
        {
            GeneratorVersion = Sample.GeneratorVersion,
            SourceProjectName = "Harbor",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        return VueGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = Sample.GeneratorVersion, TanStackQuery = true })
            .Select(file => (file.RelativePath, file.Contents))
            .Append(("lanterns.ts", OwnKeyCases.Lanterns(Framework)));
    }

    /// <summary>How a component uses the queries, and what it cannot do.</summary>
    private const string Component = """
        import { useQuery } from "@tanstack/vue-query";
        import { ref } from "vue";
        import { useHarborQueries } from "./client";
        import { useHarborClient } from "./composables/useHarborClient";
        import { lanternQueries } from "./lanterns";
        import type { Keeper, Lantern } from "./schema";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function assert<T extends true>(): T | void {}

        export function setup(props: { id: number }) {
            const page = ref(1);
            // docs:begin tanstack-vue-own-key
            const about = lanternQueries(useHarborClient());

            const details = useQuery(() => about.details(props.id));
            const keepers = useQuery(() => about.keepers(props.id, page.value));
            // docs:end tanstack-vue-own-key
            assert<Equal<typeof details.data.value, Lantern | undefined>>();
            assert<Equal<typeof keepers.data.value, Keeper[] | undefined>>();

            const q = useHarborQueries();
            // @ts-expect-error the generated options fix the type of the key
            useQuery(() => ({ ...q.lanterns.queries.get(props.id), queryKey: ["lantern", props.id, "details"] }));
        }
        """;

    [TypeScriptFact]
    public void The_Examples_Type_Check()
        => TypeScriptCheck.AssertTypeChecks([.. Files(), ("types.ts", OwnKeyCases.TypeTests(Framework)), ("component.ts", Component)]);

    [TypeScriptFact]
    public async Task The_Examples_Run_Against_A_Backend_With_A_Hub()
    {
        await using var backend = await InlineBackend.HostAsync(OwnKeyCases.Backend, listen: true);

        var output = await Task.Run(() => TypeScriptCheck.Run([.. Files(), ("main.ts", OwnKeyCases.Script(Framework, backend.BaseUrl!))], "main.ts"));

        Assert.Equal(string.Join("\n", OwnKeyCases.Output), string.Join("\n", output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
    }
}
