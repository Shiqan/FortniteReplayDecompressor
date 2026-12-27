using System.Diagnostics.CodeAnalysis;
using Unreal.Core.Contracts;
using Unreal.Core.Extensions;

namespace Unreal.Core.Models;

/// <summary>
/// Class to track all NetGuids being loaded during a replay.
/// </summary>
public sealed class NetGuidCache : INetGuidCache
{
    /// <summary>
    /// Maps net field export group name to the respective NetFieldExportGroup
    /// </summary>
    public Dictionary<string, NetFieldExportGroup> NetFieldExportGroupMap { get; } = [];

    /// <summary>
    /// Maps assigned net field export group index to the respective FNetFieldExportGroup name.
    /// </summary>
    public Dictionary<uint, string> NetFieldExportGroupIndexToGroup { get; } = [];

    /// <summary>
    /// Maps netguid to the respective FNetFieldExportGroup name.
    /// </summary>
    public Dictionary<uint, string> NetGuidToPathName { get; } = [];

    /// <summary>
    /// Maps assigned net field export group index to the respective FNetFieldExportGroup name.
    /// </summary>
    public Dictionary<uint, NetFieldExportGroup> NetFieldExportGroupMapPathFixed { get; } = [];

    IReadOnlyDictionary<string, NetFieldExportGroup> INetGuidCache.NetFieldExportGroupMap => NetFieldExportGroupMap;
    IReadOnlyDictionary<uint, string> INetGuidCache.NetFieldExportGroupIndexToGroup => NetFieldExportGroupIndexToGroup;
    IDictionary<uint, string> INetGuidCache.NetGuidToPathName => NetGuidToPathName;
    IReadOnlyDictionary<uint, NetFieldExportGroup> INetGuidCache.NetFieldExportGroupMapPathFixed => NetFieldExportGroupMapPathFixed;
    IDictionary<uint, IExternalData> INetGuidCache.ExternalData => ExternalData;

    /// <summary>
    /// Holds data about the tag dictionary
    /// </summary>
    public NetFieldExportGroup? NetworkGameplayTagNodeIndex
    {
        get
        {
            if (_networkGameplayTagNodeIndex == null)
            {
                // bUseFastReplication
                if (NetFieldExportGroupMap.TryGetValue("NetworkGameplayTagNodeIndex", out var nodeIndex))
                {
                    _networkGameplayTagNodeIndex = nodeIndex;
                }
                // bUseDynamicReplication
                else if (NetFieldExportGroupMap.TryGetValue("NetworkGameplayTagDynamicIndex", out nodeIndex))
                {
                    _networkGameplayTagNodeIndex = nodeIndex;
                }
            }
            return _networkGameplayTagNodeIndex;
        }
    }

    /// <summary>
    /// Maps a netguid to received <see cref="IExternalData"/>.
    /// </summary>
    public Dictionary<uint, IExternalData> ExternalData { get; } = [];

    private readonly Dictionary<uint, NetFieldExportGroup> _netFieldExportGroupFromIndex = [];
    private readonly Dictionary<uint, NetFieldExportGroup> _archTypeToExportGroup = [];
    private readonly Dictionary<uint, string> _cleanedPaths = [];
    private readonly Dictionary<string, string> _cleanedClassNetCache = [];
    // Path names that didn't find an export group, with the number of known export groups at that time.
    // Export groups are often exported after the first bunch of an object, so a failed path is retried once new groups are known.
    private readonly Dictionary<string, int> _failedPaths = [];
    private NetFieldExportGroup? _networkGameplayTagNodeIndex;

    internal int ExportGroupMapVersion { get; private set; }

    /// <summary>
    /// Clears export group mappings.
    /// </summary>
    public void ClearExportGroups()
    {
        NetFieldExportGroupMap.Clear();
        NetFieldExportGroupIndexToGroup.Clear();
        _netFieldExportGroupFromIndex.Clear();
        ExportGroupMapVersion++;
    }

    /// <summary>
    /// Add a <see cref="NetFieldExportGroup"/> to the GuidCache.
    /// </summary>
    public void AddToExportGroupMap(string group, NetFieldExportGroup exportGroup)
    {
        if (group.EndsWith("ClassNetCache"))
        {
            exportGroup.PathName = exportGroup.PathName.RemoveAllPathPrefixes();
        }

        NetFieldExportGroupMap[group] = exportGroup;
        NetFieldExportGroupIndexToGroup[exportGroup.PathNameIndex] = group;
        _netFieldExportGroupFromIndex[exportGroup.PathNameIndex] = exportGroup;
        ExportGroupMapVersion++;
    }

    /// <summary>
    /// Get the <see cref="NetFieldExportGroup"/> by the index.
    /// </summary>
    /// <param name="index"></param>
    /// <returns><see cref="NetFieldExportGroup"/></returns>
    public NetFieldExportGroup? GetNetFieldExportGroupFromIndex(uint? index)
    {
        if (index is null)
        {
            return null;
        }

        if (_netFieldExportGroupFromIndex.TryGetValue(index.Value, out var group))
        {
            return group;
        }

        if (NetFieldExportGroupIndexToGroup.TryGetValue(index.Value, out var groupName) &&
            NetFieldExportGroupMap.TryGetValue(groupName, out group))
        {
            _netFieldExportGroupFromIndex[index.Value] = group;
            return group;
        }

        return null;
    }

    /// <summary>
    /// Get the <see cref="NetFieldExportGroup"/> by the path.
    /// </summary>
    /// <param name="path"></param>
    /// <returns><see cref="NetFieldExportGroup"/></returns>
    public NetFieldExportGroup? GetNetFieldExportGroup(string path)
    {
        if (string.IsNullOrEmpty(path) || !NetFieldExportGroupMap.TryGetValue(path, out var group))
        {
            return null;
        }
        return group;
    }

    /// <summary>
    /// Get the <see cref="NetFieldExportGroup"/> by the Actor guid.
    /// </summary>
    /// <param name="netguid"></param>
    /// <returns><see cref="NetFieldExportGroup"/></returns>
    public NetFieldExportGroup? GetNetFieldExportGroup(uint? netguid) =>
        netguid.HasValue ? GetNetFieldExportGroup(netguid.Value) : null;

    internal NetFieldExportGroup? GetNetFieldExportGroup(uint netguid)
    {
        if (!_archTypeToExportGroup.TryGetValue(netguid, out var group))
        {
            if (!NetGuidToPathName.TryGetValue(netguid, out var path))
            {
                return null;
            }

            // Only recheck a failed path if new export groups were added since the last try
            if (_failedPaths.TryGetValue(path, out int knownGroups) && knownGroups == NetFieldExportGroupMap.Count)
            {
                return null;
            }

            if (NetFieldExportGroupMapPathFixed.TryGetValue(netguid, out group))
            {
                _archTypeToExportGroup[netguid] = group;
                return group;
            }

            foreach (var groupPathKvp in NetFieldExportGroupMap)
            {
                var candidate = groupPathKvp.Value;
                if (!_cleanedPaths.TryGetValue(candidate.PathNameIndex, out var groupPathFixed))
                {
                    groupPathFixed = groupPathKvp.Key.RemoveAllPathPrefixes();
                    _cleanedPaths[candidate.PathNameIndex] = groupPathFixed;
                }

                if (path.Contains(groupPathFixed, StringComparison.Ordinal))
                {
                    NetFieldExportGroupMapPathFixed[netguid] = candidate;
                    _archTypeToExportGroup[netguid] = candidate;

                    return candidate;
                }
            }

            var cleanedPath = path.CleanPathSuffix();
            foreach (var groupPathKvp in NetFieldExportGroupMap)
            {
                var candidate = groupPathKvp.Value;
                if (_cleanedPaths.TryGetValue(candidate.PathNameIndex, out var groupPathFixed))
                {
                    if (groupPathFixed.Contains(cleanedPath, StringComparison.Ordinal))
                    {
                        NetFieldExportGroupMapPathFixed[netguid] = candidate;
                        _archTypeToExportGroup[netguid] = candidate;

                        return candidate;
                    }
                }
            }

            _failedPaths[path] = NetFieldExportGroupMap.Count;
            return null;
        }

        return group;
    }

    internal bool TryGetClassNetCache(NetFieldExportGroup group, [NotNullWhen(returnValue: true)] out NetFieldExportGroup? netFieldExportGroup, bool useFullName)
    {
        var version = ExportGroupMapVersion;
        if (group.CachedClassNetCacheVersion == version)
        {
            netFieldExportGroup = group.CachedClassNetCache;
            return netFieldExportGroup is not null;
        }

        TryGetClassNetCache(group.PathName, out netFieldExportGroup, useFullName);
        group.CachedClassNetCache = netFieldExportGroup;
        group.CachedClassNetCacheVersion = version;
        return netFieldExportGroup is not null;
    }

    /// <summary>
    /// Tries to find the ClassNetCache for the given group path.
    /// </summary>
    /// <param name="group"></param>
    /// <returns>true if ClassNetCache was found, false otherwise</returns>
    public bool TryGetClassNetCache(string? group, [NotNullWhen(returnValue: true)] out NetFieldExportGroup? netFieldExportGroup, bool useFullName)
    {
        if (string.IsNullOrEmpty(group))
        {
            netFieldExportGroup = null;
            return false;
        }

        if (!_cleanedClassNetCache.TryGetValue(group, out var classNetCachePath))
        {
            classNetCachePath = useFullName ? $"{group}_ClassNetCache" : $"{group.RemoveAllPathPrefixes()}_ClassNetCache";
            _cleanedClassNetCache[group] = classNetCachePath;
        }

        return NetFieldExportGroupMap.TryGetValue(classNetCachePath, out netFieldExportGroup);
    }

    /// <summary>
    /// Tries to resolve the netguid using the <see cref="NetGuidToPathName"/>
    /// </summary>
    /// <param name="netguid"></param>
    /// <param name="pathName"></param>
    /// <returns>true if netguid was resolved, false otherwise</returns>
    public bool TryGetPathName(uint netguid, [NotNullWhen(returnValue: true)] out string? pathName) => NetGuidToPathName.TryGetValue(netguid, out pathName);

    /// <summary>
    /// Tries to resolve the tagIndex using the <see cref="NetworkGameplayTagNodeIndex"/>
    /// </summary>
    /// <param name="tagIndex"></param>
    /// <param name="tagName"></param>
    /// <returns>true if tag was resolved, false otherwise</returns>
    public bool TryGetTagName(uint tagIndex, [NotNullWhen(returnValue: true)] out string? tagName)
    {
        if (NetworkGameplayTagNodeIndex != null &&
            NetworkGameplayTagNodeIndex.IsValidIndex(tagIndex) &&
            NetworkGameplayTagNodeIndex.NetFieldExports[tagIndex]?.Name is { } resolvedTagName)
        {
            tagName = resolvedTagName;
            return true;
        }

        tagName = null;
        return false;
    }

    /// <summary>
    /// Tries to resolve the netguid using the <see cref="NetGuidToPathName"/>
    /// </summary>
    /// <param name="netguid"></param>
    /// <param name="pathName"></param>
    /// <returns>true if netguid was resolved, false otherwise</returns>
    public bool TryGetExternalData(uint? netguid, [NotNullWhen(returnValue: true)] out IExternalData? externalData)
    {
        if (netguid != null && ExternalData.Count > 0)
        {
            return ExternalData.Remove(netguid.Value, out externalData);
        }

        externalData = null;
        return false;
    }


    /// <summary>
    /// Empty the NetGuidCache
    /// </summary>
    public void Cleanup()
    {
        NetFieldExportGroupIndexToGroup.Clear();
        NetFieldExportGroupMap.Clear();
        NetGuidToPathName.Clear();
        //ObjectLookup.Clear();
        NetFieldExportGroupMapPathFixed.Clear();
        ExternalData.Clear();
        _networkGameplayTagNodeIndex = null;
        _archTypeToExportGroup.Clear();
        _cleanedPaths.Clear();
        _cleanedClassNetCache.Clear();
        _failedPaths.Clear();
        ExportGroupMapVersion++;
    }
}
