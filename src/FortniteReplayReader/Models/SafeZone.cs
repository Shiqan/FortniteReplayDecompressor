using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed record SafeZone
{
    public SafeZone()
    {
    }

    public SafeZone(SafeZoneIndicator safeZone)
    {
        ArgumentNullException.ThrowIfNull(safeZone);

        Radius = safeZone.Radius;
        StartShrinkTime = safeZone.SafeZoneStartShrinkTime;
        FinishShrinkTime = safeZone.SafeZoneFinishShrinkTime;
        LastRadius = safeZone.LastRadius;
        LastCenter = safeZone.LastCenter;
        NextRadius = safeZone.NextRadius;
        NextCenter = safeZone.NextCenter;
        NextNextRadius = safeZone.NextNextRadius;
        NextNextCenter = safeZone.NextNextCenter;
    }

    public float Radius { get; init; }
    public float StartShrinkTime { get; init; }
    public float FinishShrinkTime { get; init; }

    public float LastRadius { get; init; }
    public FVector? LastCenter { get; init; }

    public float NextRadius { get; init; }
    public FVector? NextCenter { get; init; }

    public float NextNextRadius { get; init; }
    public FVector? NextNextCenter { get; init; }
}
