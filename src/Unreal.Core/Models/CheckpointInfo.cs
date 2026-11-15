namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Public/LocalFileNetworkReplayStreaming.h#L65
/// </summary>
public sealed record CheckpointInfo
{
    public string Id { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Metadata { get; init; } = string.Empty;
    public uint StartTime { get; init; }
    public uint EndTime { get; init; }
    public int SizeInBytes { get; init; }
}
