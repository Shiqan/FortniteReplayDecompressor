namespace Unreal.Core.Models;

/// <summary>
/// Represents an entry in the Unreal network GUID cache.
/// </summary>
public sealed record NetGuidCacheObject
{
    public NetworkGUID OuterGuid { get; init; } = new();
    public string PathName { get; init; } = string.Empty;
    public uint NetworkChecksum { get; init; }
    public double ReadOnlyTimestamp { get; init; }
    public byte Flags { get; init; }
    public bool IsBroken { get; init; }
    public bool IsPending { get; init; }

    public bool NoLoad => (Flags & (1 << 0)) > 0;
    public bool IgnoreWhenMissing => (Flags & (1 << 1)) > 0;

    public override string ToString() => PathName;
}
