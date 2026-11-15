namespace FortniteReplayReader.Models;

public sealed record InventoryItem
{
    public int? Count { get; init; }
    public string? ItemDefinition { get; init; }
    public ushort? OrderIndex { get; init; }
    public float? Durability { get; init; }
    public int? Level { get; init; }
    public int? LoadedAmmo { get; init; }
    public uint? A { get; init; }
    public uint? B { get; init; }
    public uint? C { get; init; }
    public uint? D { get; init; }
}
