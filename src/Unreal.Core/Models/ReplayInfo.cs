using Unreal.Core.Models.Enums;

namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Public/LocalFileNetworkReplayStreaming.h#L88
/// </summary>
public sealed record ReplayInfo
{
    public uint LengthInMs { get; init; }
    public uint NetworkVersion { get; init; }
    public uint Changelist { get; init; }
    public string FriendlyName { get; init; } = string.Empty;
    public DateTime Timestamp { get; init; }
    public long TotalDataSizeInBytes { get; init; }
    public bool IsLive { get; init; }
    public bool IsCompressed { get; init; }
    public bool IsEncrypted { get; init; }
    public ReadOnlyMemory<byte> EncryptionKey { get; init; }
    public ReplayVersionHistory FileVersion { get; init; }
}
