namespace SampleBackend.Common;

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
