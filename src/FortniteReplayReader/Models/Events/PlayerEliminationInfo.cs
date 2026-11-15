using FortniteReplayReader.Models.Enums;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models.Events;

public sealed class PlayerEliminationInfo
{
    public string? Id { get; internal set; }
    public PlayerTypes PlayerType { get; internal set; }
    public FQuat Rotation { get; internal set; } = new();
    public FVector Location { get; internal set; } = new(0, 0, 0);
    public FVector Scale { get; internal set; } = new(0, 0, 0);
    public bool IsBot => PlayerType is PlayerTypes.BOT or PlayerTypes.NAMED_BOT;
}
