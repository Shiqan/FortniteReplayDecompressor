namespace FortniteReplayReader.Models;

public sealed class TeamData
{
    private readonly List<int?> _playerIds = [];
    private readonly List<string?> _playerNames = [];

    public int? TeamIndex { get; init; }
    public IReadOnlyList<int?> PlayerIds => _playerIds;
    public IReadOnlyList<string?> PlayerNames => _playerNames;
    public int? PartyOwnerId { get; internal set; }
    public int? Placement { get; internal set; }
    public uint? TeamKills { get; internal set; }

    internal void AddPlayer(int? playerId, string? playerName)
    {
        _playerIds.Add(playerId);
        _playerNames.Add(playerName);
    }
}
