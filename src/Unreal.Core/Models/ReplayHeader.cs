using Unreal.Core.Models.Enums;

namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/811c1ce579564fa92ecc22d9b70cbe9c8a8e4b9a/Engine/Source/Runtime/Engine/Classes/Engine/DemoNetDriver.h#L151
/// </summary>
public sealed record ReplayHeader
{
    /// <summary>
    /// Version number to detect version mismatches.
    /// </summary>
    public NetworkVersionHistory NetworkVersion { get; init; }

    /// <summary>
    /// Network checksum.
    /// </summary>
    public uint NetworkChecksum { get; init; }

    /// <summary>
    /// Version of the engine internal network format.
    /// </summary>
    public EngineNetworkVersionHistory EngineNetworkVersion { get; init; }

    /// <summary>
    /// Version of the game internal network format.
    /// </summary>
    public uint GameNetworkProtocolVersion { get; init; }

    /// <summary>
    /// Unique identifier of the replay.
    /// </summary>
    public string Guid { get; init; } = string.Empty;

    /// <summary>
    /// Major engine version on which the replay was recorded.
    /// </summary>
    public ushort Major { get; init; }

    /// <summary>
    /// Minor engine version on which the replay was recorded.
    /// </summary>
    public ushort Minor { get; init; }

    /// <summary>
    /// Patch engine version on which the replay was recorded.
    /// </summary>
    public ushort Patch { get; init; }

    /// <summary>
    /// Full engine version on which the replay was recorded.
    /// </summary>
    public uint Changelist { get; init; }

    /// <summary>
    /// Full engine version on which the replay was recorded.
    /// </summary>
    public string Branch { get; init; } = string.Empty;

    /// <summary>
    /// Engine package version on which the replay was recorded.
    /// </summary>
    public uint UE4Version { get; init; }

    /// <summary>
    /// Engine package version on which the replay was recorded.
    /// </summary>
    public uint UE5Version { get; init; }

    /// <summary>
    /// Licensee package version on which the replay was recorded.
    /// </summary>
    public uint PackageVersionLicenseeUE { get; init; }

    /// <summary>
    /// Name and time changes of levels loaded.
    /// </summary>
    public (string, uint)[] LevelNamesAndTimes { get; init; } = [];

    /// <summary>
    /// Replay flags.
    /// </summary>
    public ReplayHeaderFlags Flags { get; init; }

    /// <summary>
    /// Area for subclasses to write stuff.
    /// </summary>
    public string[] GameSpecificData { get; init; } = [];

    /// <summary>
    /// Target platform on which the replay was recorded.
    /// </summary>
    public string? Platform { get; init; }

    /// <summary>
    /// Target build type.
    /// </summary>
    public BuildTargetType? BuildTargetType { get; init; }

    public bool HasLevelStreamingFixes() => Flags >= ReplayHeaderFlags.HasStreamingFixes;
}
