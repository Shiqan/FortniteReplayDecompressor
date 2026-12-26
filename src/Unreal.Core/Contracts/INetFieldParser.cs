using Unreal.Core.Models;

namespace Unreal.Core.Contracts;

/// <summary>
/// Parses net field properties and RPC structs using registered net field export types.
/// </summary>
public interface INetFieldParser
{
    /// <summary>
    /// Gets the registered player controller group paths.
    /// </summary>
    IReadOnlySet<string> PlayerControllerGroups { get; }

    /// <summary>
    /// Returns whether the specified <paramref name="group"/> should be parsed.
    /// </summary>
    bool WillReadType(string group);

    /// <summary>
    /// Returns whether the specified ClassNetCache <paramref name="group"/> should be parsed.
    /// </summary>
    bool WillReadClassNetCache(string group);

    /// <summary>
    /// Tries to look up metadata for a ClassNetCache property.
    /// </summary>
    bool TryGetClassNetCacheProperty(string property, string group, out ClassNetCachePropertyMetadata metadata);

    /// <summary>
    /// Reads and populates a field on <paramref name="obj"/>.
    /// </summary>
    bool ReadField(INetFieldExportGroup obj, NetFieldExport export, uint handle, NetFieldExportGroup exportGroup, NetBitReader netBitReader, bool singleInstance = true);

    /// <summary>
    /// Creates or retrieves the export group model associated with <paramref name="group"/>.
    /// </summary>
    INetFieldExportGroup? CreateType(string group);

    /// <summary>
    /// Creates or retrieves the export group model associated with <paramref name="group"/>, caching resolved group metadata on <paramref name="group"/>.
    /// </summary>
    INetFieldExportGroup? CreateType(NetFieldExportGroup group);

    /// <summary>
    /// Creates an <see cref="IProperty"/> instance associated with a ClassNetCache RPC property.
    /// </summary>
    IProperty? CreatePropertyType(string group, string propertyName);
}
