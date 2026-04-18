namespace SignWeave.Config;

public sealed record SerializationOverride
{
    public SurfaceOverride? Rest { get; init; }
    public SurfaceOverride? SignalR { get; init; }
}

public sealed record SurfaceOverride
{
    public string? PropertyNaming { get; init; }
    public string? EnumNaming { get; init; }
}
