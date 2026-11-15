using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class KillFeedEntry
{
    public int? PlayerId { get; internal set; }
    public string? PlayerName { get; internal set; }
    public bool PlayerIsBot { get; internal set; }

    public int? FinisherOrDowner { get; internal set; }
    public string? FinisherOrDownerName { get; internal set; }
    public bool FinisherOrDownerIsBot { get; internal set; }

    public float? ReplicatedWorldTimeSeconds { get; init; }
    public double? ReplicatedWorldTimeSecondsDouble { get; init; }
    public float? Distance { get; internal set; }
    public int? DeathCause { get; internal set; }
    public FVector? DeathLocation { get; internal set; }
    public int? DeathCircumstance { get; internal set; }
    public IEnumerable<string?>? DeathTags { get; internal set; }

    public bool IsDowned { get; internal set; }
    public bool IsRevived { get; internal set; }
}
