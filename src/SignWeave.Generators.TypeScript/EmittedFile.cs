namespace SignWeave.Generators.TypeScript;

/// <summary>
/// One generated file. <see cref="RelativePath"/> uses forward slashes (TS
/// convention) regardless of host OS.
/// </summary>
public sealed record EmittedFile(string RelativePath, string Contents)
{
    private readonly string _contents = WithLfLineEndings(Contents);

    /// <summary>
    /// The file's text, with LF line endings on every OS. The emitters build text with
    /// <c>AppendLine</c>, which writes the platform's line ending; the same input has to give
    /// the same bytes everywhere (#161).
    /// </summary>
    public string Contents
    {
        get => _contents;
        init => _contents = WithLfLineEndings(value);
    }

    private static string WithLfLineEndings(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
