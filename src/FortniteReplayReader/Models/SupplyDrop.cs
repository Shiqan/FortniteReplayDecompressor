using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class SupplyDrop
{
    public SupplyDrop()
    {
    }

    public SupplyDrop(uint channelIndex, NetFieldExports.SupplyDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);

        Id = channelIndex;
        FallHeight = drop.FallHeight;
        FallSpeed = drop.FallSpeed;
    }

    public uint Id { get; init; }
    public bool HasSpawnedPickups { get; internal set; }
    public bool Looted { get; internal set; }
    public float? LootedTime { get; internal set; }
    public double? LootedTimeDouble { get; internal set; }
    public bool BalloonPopped { get; internal set; }
    public float? BalloonPoppedTime { get; internal set; }
    public double? BalloonPoppedTimeDouble { get; internal set; }
    public float FallSpeed { get; init; }
    public FVector? LandingLocation { get; internal set; }
    public float FallHeight { get; init; }
}
