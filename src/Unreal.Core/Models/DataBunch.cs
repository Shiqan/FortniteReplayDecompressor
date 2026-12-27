using Unreal.Core.Models.Enums;

namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Public/Net/DataBunch.h#L112
/// </summary>
public sealed class DataBunch
{
    public DataBunch()
    {
        Archive = new NetBitReader();
    }

    public DataBunch(DataBunch InBunch)
    {
        Archive = InBunch.Archive;
        CopyFrom(InBunch);
    }

    internal void CopyFrom(DataBunch inBunch)
    {
        Archive = inBunch.Archive;
        Channel = inBunch.Channel;
        PacketId = inBunch.PacketId;
        ChIndex = inBunch.ChIndex;
#pragma warning disable CS0618 // Internal back-compat copy of deprecated field
        ChType = inBunch.ChType;
#pragma warning restore CS0618
        ChName = inBunch.ChName;
        ChSequence = inBunch.ChSequence;
        bOpen = inBunch.bOpen;
        bClose = inBunch.bClose;
        bDormant = inBunch.bDormant;
        bIsReplicationPaused = inBunch.bIsReplicationPaused;
        bReliable = inBunch.bReliable;
        bPartial = inBunch.bPartial;
        bPartialInitial = inBunch.bPartialInitial;
        bPartialFinal = inBunch.bPartialFinal;
        bHasPackageMapExports = inBunch.bHasPackageMapExports;
        bHasMustBeMappedGUIDs = inBunch.bHasMustBeMappedGUIDs;
        bIgnoreRPCs = inBunch.bIgnoreRPCs;
        CloseReason = inBunch.CloseReason;
    }

    public FBitArchive Archive { get; set; }
    internal UChannel? Channel { get; set; }
    public int PacketId { get; set; }
    public uint ChIndex { get; set; }

    /// <summary>
    ///
    /// </summary>
    [Obsolete("UE_DEPRECATED(4.22, \"ChType deprecated in favor of ChName.\")")]
    public ChannelType ChType { get; set; }
    public ChannelName ChName { get; set; }
    public int ChSequence { get; set; }
    public bool bOpen { get; set; }
    public bool bClose { get; set; }

    /// <summary>
    /// Close, but go dormant
    /// </summary>
    public bool bDormant { get; set; }

    /// <summary>
    /// Replication on this channel is being paused by the server
    /// </summary>
    public bool bIsReplicationPaused { get; set; }
    public bool bReliable { get; set; }

    /// <summary>
    /// Not a complete bunch
    /// </summary>
    public bool bPartial { get; set; }

    /// <summary>
    /// The first bunch of a partial bunch
    /// </summary>
    public bool bPartialInitial { get; set; }

    /// <summary>
    ///  This bunch marks the end of the CustomExports data that needs to be processed immediately (not queued)
    /// </summary>
    public bool bHasPartialCustomExportsFinalBit { get; set; }

    /// <summary>
    /// The final bunch of a partial bunch
    /// </summary>
    public bool bPartialFinal { get; set; }

    /// <summary>
    /// This bunch has networkGUID name/id pairs
    /// </summary>
    public bool bHasPackageMapExports { get; set; }  // T

    /// <summary>
    /// This bunch has guids that must be mapped before we can process this bunch
    /// </summary>
    public bool bHasMustBeMappedGUIDs { get; set; }
    public bool bIgnoreRPCs { get; set; }
    public ChannelCloseReason CloseReason { get; set; }
}
