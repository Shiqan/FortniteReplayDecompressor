namespace FortniteReplayReader.Models;

public sealed class GameData
{
    private readonly List<string?> _activeGameplayModifiers = [];

    public string? GameSessionId { get; internal set; }
    public DateTime? UtcTimeStartedMatch { get; internal set; }
    public float? MatchEndTime { get; internal set; }
    public string? MapInfo { get; internal set; }
    public string? CurrentPlaylist { get; internal set; }
    public IEnumerable<string?>? AdditionalPlaylistLevels { get; internal set; }
    public IReadOnlyList<string?> ActiveGameplayModifiers => _activeGameplayModifiers;

    /// <summary>
    /// Actor Id of recording player.
    /// </summary>
    public uint? RecorderId { get; internal set; }

    public int? MaxPlayers { get; internal set; }
    public int? TotalTeams { get; internal set; }
    public int? TotalBots { get; internal set; }
    public int? TeamSize { get; internal set; }
    public int? TotalPlayerStructures { get; internal set; }

    public bool IsTournamentRound => TournamentRound > 0;
    public int? TournamentRound { get; internal set; }
    public bool? IsLargeTeamGame { get; internal set; }

    public float? AircraftStartTime { get; internal set; }
    public float? SafeZonesStartTime { get; internal set; }

    public uint? WinningTeam { get; internal set; }
    public IEnumerable<int>? WinningPlayerIds { get; internal set; }

    internal void AddGameplayModifier(string? modifier) => _activeGameplayModifiers.Add(modifier);
}
