using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class MapData
{
    private readonly List<SafeZone> _safeZones = [];
    private readonly List<Llama> _llamas = [];
    private readonly List<SupplyDrop> _supplyDrops = [];
    private readonly List<RebootVan> _rebootVans = [];

    public IEnumerable<BattleBus>? BattleBusFlightPaths { get; internal set; }
    public IReadOnlyList<SafeZone> SafeZones => _safeZones;
    public IReadOnlyList<Llama> Llamas => _llamas;
    public IReadOnlyList<SupplyDrop> SupplyDrops => _supplyDrops;
    public IReadOnlyList<RebootVan> RebootVans => _rebootVans;

    public FVector2D? WorldGridStart { get; internal set; }
    public FVector2D? WorldGridEnd { get; internal set; }
    public FVector2D? WorldGridSpacing { get; internal set; }
    public int? GridCountX { get; internal set; }
    public int? GridCountY { get; internal set; }
    public FVector2D? WorldGridTotalSize { get; internal set; }

    internal void AddSafeZone(SafeZone safeZone) => _safeZones.Add(safeZone);
    internal void AddLlama(Llama llama) => _llamas.Add(llama);
    internal void AddSupplyDrop(SupplyDrop supplyDrop) => _supplyDrops.Add(supplyDrop);
    internal void AddRebootVan(RebootVan rebootVan) => _rebootVans.Add(rebootVan);
}
