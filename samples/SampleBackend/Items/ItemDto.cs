namespace SampleBackend.Items;

public sealed record ItemDto(Guid Id, string Name, ItemCategory Category);
