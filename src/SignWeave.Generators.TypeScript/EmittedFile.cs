namespace SignWeave.Generators.TypeScript;

/// <summary>
/// One generated file. <see cref="RelativePath"/> uses forward slashes (TS
/// convention) regardless of host OS.
/// </summary>
public sealed record EmittedFile(string RelativePath, string Contents);
