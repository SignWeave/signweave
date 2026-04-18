namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Hard validator error raised during IR construction when the source code
/// expresses a shape SignWeave cannot generate clients for soundly.
/// </summary>
public sealed class ExtractionException : Exception
{
    public ExtractionException(string message) : base(message)
    {
    }

    public ExtractionException(string message, Exception inner) : base(message, inner)
    {
    }
}
