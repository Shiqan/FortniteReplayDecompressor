using FortniteReplayReader.Models.Events;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class FortniteReplay : Replay
{
    private readonly List<PlayerElimination> _eliminations = [];

    /// <summary>
    /// Eliminations found in the event chunks. See <see cref="KillFeed"/> for a much more detailed list of eliminations.
    /// </summary>
    public IReadOnlyList<PlayerElimination> Eliminations => _eliminations;

    /// <summary>
    /// Personal stats found in the event chunk.
    /// </summary>
    public Stats? Stats { get; internal set; }

    /// <summary>
    /// Team stats found in the event chunk.
    /// </summary>
    public TeamStats? TeamStats { get; internal set; }

    /// <summary>
    /// Generic game information found in the network chunks.
    /// </summary>
    public GameData GameData { get; internal set; } = new();

    /// <summary>
    /// Team information.
    /// </summary>
    public IReadOnlyCollection<TeamData> TeamData { get; internal set; } = Array.Empty<TeamData>();

    /// <summary>
    /// Player information.
    /// </summary>
    public IReadOnlyCollection<PlayerData> PlayerData { get; internal set; } = Array.Empty<PlayerData>();

    /// <summary>
    /// Eliminations based on the network chunks.
    /// </summary>
    public IReadOnlyList<KillFeedEntry> KillFeed { get; internal set; } = Array.Empty<KillFeedEntry>();

    /// <summary>
    /// Map information.
    /// </summary>
    public MapData MapData { get; internal set; } = new();

    internal void AddElimination(PlayerElimination elimination) => _eliminations.Add(elimination);
}
