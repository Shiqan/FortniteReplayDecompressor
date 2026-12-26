using Unreal.Core.Contracts;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Configuration options controlling replay parsing behavior.
/// </summary>
public sealed class ReplayReaderOptions
{
    /// <summary>
    /// Gets or sets the minimum <see cref="Models.Enums.ParseMode"/> required for exported fields and groups to be parsed.
    /// </summary>
    public ParseMode ParseMode { get; set; } = ParseMode.Normal;

    /// <summary>
    /// Gets the set of export group types excluded from parsing.
    /// </summary>
    public ISet<Type> IgnoredExportGroups { get; } = new HashSet<Type>();

    /// <summary>
    /// Excludes <typeparamref name="T"/> from net-field parsing.
    /// </summary>
    public ReplayReaderOptions IgnoreExportGroup<T>() where T : INetFieldExportGroup =>
        IgnoreExportGroup(typeof(T));

    /// <summary>
    /// Excludes <paramref name="type"/> from net-field parsing.
    /// </summary>
    public ReplayReaderOptions IgnoreExportGroup(Type type)
    {
        ValidateIgnoredExportGroup(type);
        IgnoredExportGroups.Add(type);
        return this;
    }

    /// <summary>
    /// Excludes the specified export group <paramref name="types"/> from net-field parsing.
    /// </summary>
    public ReplayReaderOptions IgnoreExportGroups(params Type[] types) =>
        IgnoreExportGroups((IEnumerable<Type>)types);

    /// <summary>
    /// Excludes the specified export group <paramref name="types"/> from net-field parsing.
    /// </summary>
    public ReplayReaderOptions IgnoreExportGroups(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);

        foreach (var type in types)
        {
            ValidateIgnoredExportGroup(type, nameof(types));
            IgnoredExportGroups.Add(type);
        }

        return this;
    }

    internal static void ValidateIgnoredExportGroup(Type type, string paramName = "type")
    {
        ArgumentNullException.ThrowIfNull(type, paramName);

        if (!typeof(INetFieldExportGroup).IsAssignableFrom(type))
        {
            throw new ArgumentException(
                $"Type '{type.FullName}' must implement {nameof(INetFieldExportGroup)} to be ignored.",
                paramName);
        }
    }
}
