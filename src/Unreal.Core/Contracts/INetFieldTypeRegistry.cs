using Unreal.Core.Models.Enums;

namespace Unreal.Core.Contracts;

/// <summary>
/// Immutable registry of compiled net-field export groups, ClassNetCaches, and <see cref="IProperty"/> types.
/// </summary>
public interface INetFieldTypeRegistry
{
    /// <summary>
    /// Gets the active <see cref="ParseMode"/> used when filtering registered types.
    /// </summary>
    ParseMode ParseMode { get; }

    /// <summary>
    /// Gets all explicitly registered or discovered export and property types.
    /// </summary>
    IReadOnlySet<Type> RegisteredTypes { get; }

    /// <summary>
    /// Gets the export group types excluded from parsing.
    /// </summary>
    IReadOnlySet<Type> IgnoredTypes { get; }

    /// <summary>
    /// Gets all registered <see cref="IProperty"/> implementations.
    /// </summary>
    IReadOnlyCollection<Type> PropertyTypes { get; }

    /// <summary>
    /// Gets all registered player controller group paths.
    /// </summary>
    IReadOnlySet<string> PlayerControllerGroups { get; }

    /// <summary>
    /// Determines whether the given export <paramref name="group"/> path or prefix is registered.
    /// </summary>
    bool WillReadType(string group);

    /// <summary>
    /// Determines whether the given ClassNetCache <paramref name="group"/> path is registered.
    /// </summary>
    bool WillReadClassNetCache(string group);
}
