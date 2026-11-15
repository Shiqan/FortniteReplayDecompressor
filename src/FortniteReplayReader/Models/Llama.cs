using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class Llama
{
    public Llama()
    {
    }

    public Llama(uint channelIndex, SupplyDropLlama drop)
    {
        ArgumentNullException.ThrowIfNull(drop);

        Id = channelIndex;
        Looted = drop.Looted;
        LandingLocation = drop.FinalDestination;
        Location = drop.ReplicatedMovement?.Location;
        HasSpawnedPickups = drop.bHasSpawnedPickups;
    }

    public uint Id { get; init; }
    public FVector? Location { get; internal set; }
    public bool HasSpawnedPickups { get; internal set; }
    public bool Looted { get; internal set; }
    public float? LootedTime { get; internal set; }
    public double? LootedTimeDouble { get; internal set; }
    public FVector? LandingLocation { get; internal set; }
}
