namespace SignWeave.Core.Diagnostics;

/// <summary>A stable diagnostic code and its short title (ADR 0021, <c>docs/diagnostics.md</c>).</summary>
public sealed record DiagnosticDescriptor(string Code, string Title);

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

    /// <summary><c>Subject: Message</c>, without the code.</summary>
    public string Text => $"{Subject}: {Message}";

    public override string ToString() => $"{Code}: {Text}";
}
