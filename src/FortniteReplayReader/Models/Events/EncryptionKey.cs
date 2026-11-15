namespace FortniteReplayReader.Models.Events;

public sealed class EncryptionKey : BaseEvent
{
    public string? Key { get; init; }
}
