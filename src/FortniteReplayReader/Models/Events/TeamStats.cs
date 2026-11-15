namespace FortniteReplayReader.Models.Events;

public sealed class TeamStats : BaseEvent
{
    public uint Unknown { get; init; }
    public uint Position { get; init; }
    public uint TotalPlayers { get; init; }
}
