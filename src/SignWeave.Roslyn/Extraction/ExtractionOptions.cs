using SignWeave.Config;

namespace SignWeave.Roslyn.Extraction;

public sealed record ExtractionOptions
{
    public required string IrVersion { get; init; }
    public required string GeneratorVersion { get; init; }
    public required string SourceProjectName { get; init; }
    public string Target { get; init; } = "default";

    /// <summary>
    /// Optional parsed <c>signweave.yaml</c>. When non-null, the resolver
    /// applies per-target include/exclude rules on top of source-level attributes.
    /// </summary>
    public SignWeaveConfig? Config { get; init; }

    /// <summary>
    /// Whether the result explains the filter decisions (<see cref="ExtractionResult.Explanation"/>,
    /// #83). Off for generation, which then records nothing and produces what it produced before.
    /// </summary>
    public bool Explain { get; init; }

    /// <summary>
    /// The backend project's folder, which the explanation's locations are relative to (#83).
    /// <see cref="SymbolExtractor.ExtractFromProjectAsync(string, IReadOnlyList{ExtractionOptions}, System.Threading.CancellationToken)"/>
    /// sets it where it is null. Null: the locations are the paths of the syntax trees as they are.
    /// </summary>
    public string? ProjectDirectory { get; init; }
}
