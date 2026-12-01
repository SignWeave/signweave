using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The backend cannot be loaded or compiled well enough to trust a client of it (#260): it was not
/// restored, its sources are missing, it does not compile, or MSBuild cannot open it. Raised by
/// <see cref="SymbolExtractor.ExtractFromProjectAsync(string, IReadOnlyList{ExtractionOptions}, CancellationToken)"/>
/// before anything is extracted, so a caller writes nothing.
/// </summary>
public sealed class UnreadableBackendException : Exception
{
    public UnreadableBackendException(IReadOnlyList<SignWeaveDiagnostic> errors)
        : base(string.Join("\n", errors.Select(e => e.ToString())))
        => Errors = errors;

    /// <summary>The SW9xxx errors, each with its code (<see cref="DiagnosticSeverity.Error"/>).</summary>
    public IReadOnlyList<SignWeaveDiagnostic> Errors { get; }
}
