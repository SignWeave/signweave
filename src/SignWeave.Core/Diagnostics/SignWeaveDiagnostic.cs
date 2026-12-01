namespace SignWeave.Core.Diagnostics;

/// <summary>A stable diagnostic code, its short title and its severity (ADR 0021, <c>docs/diagnostics.md</c>).</summary>
public sealed record DiagnosticDescriptor(string Code, string Title, DiagnosticSeverity Severity = DiagnosticSeverity.Warning);

/// <summary>
/// How much a diagnostic weighs (ADR 0039). A code has one severity.
/// </summary>
public enum DiagnosticSeverity
{
    /// <summary>
    /// The client is less complete or less exact than the server, or a setting does not do what
    /// it says. <c>--warnings-as-errors</c> and a warnings baseline apply to it.
    /// </summary>
    Warning,

    /// <summary>
    /// A remark that needs no action: it is printed, never fails a run, and never needs a
    /// baseline entry. MSBuild logs it as a message.
    /// </summary>
    Info,
}

/// <summary>
/// A warning reported while extracting or generating a client.
/// </summary>
/// <param name="Descriptor">The stable code and title.</param>
/// <param name="Subject">
/// What the warning is about, stable across machines and runs — an operation (<c>Items.GetImage</c>),
/// a hub method, a type, a config key or a project file name. Together with the code it is the key
/// of a warnings-baseline entry.
/// </param>
/// <param name="Message">The human-readable explanation.</param>
public sealed record SignWeaveDiagnostic(DiagnosticDescriptor Descriptor, string Subject, string Message)
{
    public string Code => Descriptor.Code;

    /// <summary>The severity of the code.</summary>
    public DiagnosticSeverity Severity => Descriptor.Severity;

    /// <summary>Whether it is an info, which never fails a run (<see cref="DiagnosticSeverity.Info"/>).</summary>
    public bool IsInfo => Descriptor.Severity == DiagnosticSeverity.Info;

    /// <summary><c>Subject: Message</c>, without the code.</summary>
    public string Text => $"{Subject}: {Message}";

    public override string ToString() => $"{Code}: {Text}";
}
