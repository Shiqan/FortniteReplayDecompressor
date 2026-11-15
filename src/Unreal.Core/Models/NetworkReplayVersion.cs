namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Core/Public/Misc/NetworkVersion.h#L18
/// </summary>
public sealed record NetworkReplayVersion
{
    public ushort Major { get; init; }
    public ushort Minor { get; init; }
    public ushort Patch { get; init; }
    public uint Changelist { get; init; }
    public string Branch { get; init; } = string.Empty;
}
