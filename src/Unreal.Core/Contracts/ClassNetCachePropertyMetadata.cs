namespace Unreal.Core.Contracts;

/// <summary>
/// Metadata describing a registered RPC or custom struct property on a ClassNetCache type.
/// </summary>
public readonly record struct ClassNetCachePropertyMetadata(
    string Name,
    string PathName,
    bool EnablePropertyChecksum,
    bool IsFunction,
    bool IsCustomStruct);
