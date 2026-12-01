using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Diagnostics;
using SignWeave.Config;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Cli.Commands;

/// <summary>
/// <c>signweave inspect --explain [&lt;symbol&gt;]</c> (#83, ADR 0004 addendum): for each target,
/// why every type, controller, action, hub, hub method and event that the extraction considered
/// is in the client or not. It writes nothing and gates nothing; generation is untouched.
/// </summary>
internal static class InspectCommand
{
    public static async Task<int> RunAsync(CliOptions options, TextWriter stdout, TextWriter stderr)
    {
        if (string.IsNullOrEmpty(options.Project))
        {
            stderr.WriteLine("error: --project is required.");
            return 1;
        }
        if (!File.Exists(options.Project))
        {
            stderr.WriteLine($"error: project file not found: {options.Project}");
            return 1;
        }

        try
        {
            SignWeaveConfig? config = null;
            if (!string.IsNullOrEmpty(options.Config))
            {
                if (!File.Exists(options.Config))
                {
                    stderr.WriteLine($"error: config file not found: {options.Config}");
                    return 1;
                }
                config = ConfigLoader.Load(options.Config);
            }

            var targets = Targets(options, config, stderr);
            if (targets is null)
                return 1;

            var extractions = await SymbolExtractor.ExtractFromProjectAsync(options.Project, targets.Select(target => new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.0.0",
                SourceProjectName = Path.GetFileNameWithoutExtension(options.Project),
                Target = target,
                Config = config,
                Explain = true,
            }).ToList());

            var explanations = extractions.Select(e => Narrowed(e.Explanation!, options.ExplainFilter)).ToList();
            if (options.Json)
                WriteJson(explanations, stdout);
            else
                WriteText(explanations, options.ExplainFilter, stdout);
            return 0;
        }
        catch (UnreadableBackendException ex)
        {
            return BackendErrors.Report(ex, stderr);
        }
        catch (Exception ex)
        {
            stderr.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    /// <summary>The targets as <c>generate</c> takes them: <c>--target</c>, else every configured one, else <c>typescript</c>.</summary>
    private static List<string>? Targets(CliOptions options, SignWeaveConfig? config, TextWriter stderr)
    {
        if (options.Target is { } name)
        {
            if (config?.FindTarget(name) is null && !Adapters.IsKnown(name))
            {
                stderr.WriteLine($"error: target '{name}' is neither a target in the config nor an adapter ({string.Join(", ", Adapters.All)}).");
                return null;
            }
            return [name];
        }
        return config is { Targets.Count: > 0 } ? config.Targets.Select(t => t.Name!).ToList() : [Adapters.TypeScript];
    }

    /// <summary>
    /// The entries whose full name contains the filter (ignoring case), or that a pattern with
    /// <c>*</c> matches, as <c>include</c> and <c>exclude</c> match.
    /// </summary>
    internal static FilterExplanation Narrowed(FilterExplanation explanation, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
            return explanation;
        bool Matches(string symbol) => filter.Contains('*')
            ? GlobMatcher.Matches(filter, symbol)
            : symbol.Contains(filter, StringComparison.OrdinalIgnoreCase);
        // An action is also named by the controller that serves it, as operations patterns and
        // SW5007 name it; for an inherited action that is not the class that declares it (ADR 0039).
        bool MatchesServed(ExplainedSymbol s)
            => (s.Operations ?? []).Any(o => Matches($"{o.Controller}.{s.Symbol[(s.Symbol.LastIndexOf('.') + 1)..]}"));
        return explanation with { Symbols = explanation.Symbols.Where(s => Matches(s.Symbol) || MatchesServed(s)).ToList() };
    }

    private static void WriteText(IReadOnlyList<FilterExplanation> explanations, string? filter, TextWriter stdout)
    {
        var first = true;
        foreach (var explanation in explanations)
        {
            if (!first)
                stdout.WriteLine();
            first = false;

            var counts = string.Join(", ", new[] { "generated", "excluded", "left out" }
                .Select(status => $"{explanation.Symbols.Count(s => s.Status == status)} {status}"));
            stdout.WriteLine($"Target '{explanation.Target}' ({explanation.Adapter}): {explanation.Symbols.Count} {(explanation.Symbols.Count == 1 ? "symbol" : "symbols")}, {counts}");
            if (explanation.Symbols.Count == 0 && filter is not null)
            {
                stdout.WriteLine(
                    $"  No type, controller, action, hub, hub method or event matches '{filter}'. What is not listed is not read as one: "
                    + "an action needs attribute routing and to be public, a hub has to derive from Hub, and a type is considered when an action or a hub method reaches it.");
                continue;
            }

            foreach (var symbol in explanation.Symbols)
            {
                stdout.WriteLine();
                var name = symbol.RenamedTo is null ? symbol.Symbol : $"{symbol.Symbol} as {symbol.RenamedTo} ({symbol.RenameSource})";
                stdout.WriteLine($"  {symbol.Status,-10} {symbol.Kind,-11} {name}{(symbol.Project is null ? "" : $" (project {symbol.Project})")}");
                stdout.WriteLine($"             {symbol.Because}");
                // A query or a mutation (ADR 0039); an inherited action names the controller it is served under.
                foreach (var operation in symbol.Operations ?? [])
                {
                    var under = symbol.Symbol.StartsWith(operation.Controller + ".", StringComparison.Ordinal) ? "" : $" under {operation.Controller}";
                    stdout.WriteLine($"             {operation.Kind} ({operation.Method}{under}): {operation.Because}");
                }
                foreach (var diagnostic in symbol.Diagnostics)
                    stdout.WriteLine($"             {diagnostic}");
            }
        }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static void WriteJson(IReadOnlyList<FilterExplanation> explanations, TextWriter stdout)
        => stdout.WriteLine(JsonSerializer.Serialize(new { targets = explanations }, Json).Replace("\r\n", "\n", StringComparison.Ordinal));
}
