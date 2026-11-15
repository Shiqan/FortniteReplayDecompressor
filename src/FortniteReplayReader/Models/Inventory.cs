namespace FortniteReplayReader.Models;

public sealed class Inventory
{
    private readonly List<InventoryItem> _items = [];

    public uint? Id { get; init; }
    public uint? ReplayPawn { get; internal set; }
    public int? PlayerId { get; internal set; }
    public string? PlayerName { get; internal set; }
    public IReadOnlyList<InventoryItem> Items => _items;

    internal void AddItem(InventoryItem item) => _items.Add(item);
}
