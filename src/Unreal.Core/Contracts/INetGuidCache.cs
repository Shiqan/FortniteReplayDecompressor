using System.Diagnostics.CodeAnalysis;
using Unreal.Core.Models;

namespace Unreal.Core.Contracts;

/// <summary>
/// Tracks NetGuids, export groups, and external data while parsing a replay.
/// </summary>
public interface INetGuidCache
{
    /// <summary>
    /// Maps net field export group name to the respective <see cref="NetFieldExportGroup"/>.
    /// </summary>
    IReadOnlyDictionary<string, NetFieldExportGroup> NetFieldExportGroupMap { get; }

    /// <summary>
    /// Maps assigned net field export group index to the respective group name.
    /// </summary>
    IReadOnlyDictionary<uint, string> NetFieldExportGroupIndexToGroup { get; }

    /// <summary>
    /// Maps netguid to the respective path name.
    /// </summary>
    IDictionary<uint, string> NetGuidToPathName { get; }

    /// <summary>
    /// Maps netguid to resolved <see cref="NetFieldExportGroup"/> after path matching.
    /// </summary>
    IReadOnlyDictionary<uint, NetFieldExportGroup> NetFieldExportGroupMapPathFixed { get; }

    /// <summary>
    /// Holds data about the gameplay tag dictionary.
    /// </summary>
    NetFieldExportGroup? NetworkGameplayTagNodeIndex { get; }

    /// <summary>
    /// Maps a netguid to received <see cref="IExternalData"/>.
    /// </summary>
    IDictionary<uint, IExternalData> ExternalData { get; }

    /// <summary>
    /// Clears export group mappings.
    /// </summary>
    void ClearExportGroups();

    /// <summary>
    /// Adds a <see cref="NetFieldExportGroup"/> to the cache.
    /// </summary>
    void AddToExportGroupMap(string group, NetFieldExportGroup exportGroup);

    /// <summary>
    /// Gets the <see cref="NetFieldExportGroup"/> by index.
    /// </summary>
    NetFieldExportGroup? GetNetFieldExportGroupFromIndex(uint? index);

    /// <summary>
    /// Gets the <see cref="NetFieldExportGroup"/> by path.
    /// </summary>
    NetFieldExportGroup? GetNetFieldExportGroup(string path);

    /// <summary>
    /// Gets the <see cref="NetFieldExportGroup"/> by actor or archetype netguid.
    /// </summary>
    NetFieldExportGroup? GetNetFieldExportGroup(uint? netguid);

    /// <summary>
    /// Tries to find the ClassNetCache for the given group path.
    /// </summary>
    bool TryGetClassNetCache(string? group, [NotNullWhen(true)] out NetFieldExportGroup? netFieldExportGroup, bool useFullName);

    /// <summary>
    /// Tries to resolve the netguid to its path name.
    /// </summary>
    bool TryGetPathName(uint netguid, [NotNullWhen(true)] out string? pathName);

    /// <summary>
    /// Tries to resolve the tag index to its tag name.
    /// </summary>
    bool TryGetTagName(uint tagIndex, [NotNullWhen(true)] out string? tagName);

    /// <summary>
    /// Tries to retrieve and consume external data for the specified netguid.
    /// </summary>
    bool TryGetExternalData(uint? netguid, [NotNullWhen(true)] out IExternalData? externalData);

    /// <summary>
    /// Clears all state held by the cache.
    /// </summary>
    void Cleanup();
}
