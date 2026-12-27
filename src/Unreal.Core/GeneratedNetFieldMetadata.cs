using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Unreal.Core.Contracts;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Registry of compile-time source-generated metadata, factories, and direct property setters for NetField types.
/// </summary>
public static class GeneratedNetFieldMetadataRegistry
{
    private static readonly ConcurrentDictionary<Type, GeneratedNetFieldTypeMetadata> s_metadata = new();

    /// <summary>
    /// Registers generated metadata entries emitted by the incremental source generator.
    /// </summary>
    public static void Register(GeneratedNetFieldTypeMetadata[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            s_metadata[entry.Type] = entry;
        }
    }

    /// <summary>
    /// Attempts to retrieve source-generated metadata for <paramref name="type"/>.
    /// </summary>
    public static bool TryGet(Type type, [NotNullWhen(true)] out GeneratedNetFieldTypeMetadata? metadata) =>
        s_metadata.TryGetValue(type, out metadata);

    /// <summary>
    /// Attempts to retrieve a source-generated factory for an <see cref="INetFieldExportGroup"/> type.
    /// </summary>
    public static bool TryGetExportFactory(Type type, [NotNullWhen(true)] out Func<INetFieldExportGroup>? factory)
    {
        if (s_metadata.TryGetValue(type, out var metadata) && metadata.ExportFactory is not null)
        {
            factory = metadata.ExportFactory;
            return true;
        }

        factory = null;
        return false;
    }

    /// <summary>
    /// Attempts to retrieve a source-generated factory for an <see cref="IProperty"/> type.
    /// </summary>
    public static bool TryGetPropertyFactory(Type type, [NotNullWhen(true)] out Func<IProperty>? factory)
    {
        if (s_metadata.TryGetValue(type, out var metadata) && metadata.PropertyFactory is not null)
        {
            factory = metadata.PropertyFactory;
            return true;
        }

        factory = null;
        return false;
    }
}

/// <summary>
/// Compile-time generated metadata and factories for a single NetField export group, ClassNetCache, or <see cref="IProperty"/> type.
/// </summary>
public sealed class GeneratedNetFieldTypeMetadata(
    Type type,
    Func<INetFieldExportGroup>? exportFactory,
    Func<IProperty>? propertyFactory,
    string? groupPath,
    ParseMode groupMinimalParseMode,
    string? groupPrefix,
    ParseMode groupPrefixMinimalParseMode,
    string? subGroupPath,
    ParseMode subGroupMinimalParseMode,
    string? classNetCachePath,
    ParseMode classNetCacheMinimalParseMode,
    string? playerControllerPath,
    GeneratedNetFieldPropertyMetadata[] properties,
    GeneratedClassNetCachePropertyMetadata[] classNetCacheProperties)
{
    public Type Type { get; } = type;
    public Func<INetFieldExportGroup>? ExportFactory { get; } = exportFactory;
    public Func<IProperty>? PropertyFactory { get; } = propertyFactory;
    public string? GroupPath { get; } = groupPath;
    public ParseMode GroupMinimalParseMode { get; } = groupMinimalParseMode;
    public string? GroupPrefix { get; } = groupPrefix;
    public ParseMode GroupPrefixMinimalParseMode { get; } = groupPrefixMinimalParseMode;
    public string? SubGroupPath { get; } = subGroupPath;
    public ParseMode SubGroupMinimalParseMode { get; } = subGroupMinimalParseMode;
    public string? ClassNetCachePath { get; } = classNetCachePath;
    public ParseMode ClassNetCacheMinimalParseMode { get; } = classNetCacheMinimalParseMode;
    public string? PlayerControllerPath { get; } = playerControllerPath;
    public GeneratedNetFieldPropertyMetadata[] Properties { get; } = properties;
    public GeneratedClassNetCachePropertyMetadata[] ClassNetCacheProperties { get; } = classNetCacheProperties;
}

/// <summary>
/// Compile-time generated metadata and direct setter delegate for a <c>[NetFieldExport]</c> or <c>[NetFieldExportHandle]</c> property.
/// </summary>
public sealed class GeneratedNetFieldPropertyMetadata(
    string propertyName,
    Type propertyType,
    bool isHandle,
    string? exportName,
    uint handle,
    RepLayoutCmdType repLayoutType,
    ParseMode? minimalParseMode,
    bool hasRepMovement,
    VectorQuantization locationQuantizationLevel,
    RotatorQuantization rotationQuantizationLevel,
    VectorQuantization velocityQuantizationLevel,
    Type? arrayElementType,
    object? defaultValue,
    Action<INetFieldExportGroup, object?>? setter,
    Func<INetFieldExportGroup, NetBitReader, bool>? readAndSet = null,
    Action<INetFieldExportGroup>? resetAction = null)
{
    public string PropertyName { get; } = propertyName;
    public Type PropertyType { get; } = propertyType;
    public bool IsHandle { get; } = isHandle;
    public string? ExportName { get; } = exportName;
    public uint Handle { get; } = handle;
    public RepLayoutCmdType RepLayoutType { get; } = repLayoutType;
    public ParseMode? MinimalParseMode { get; } = minimalParseMode;
    public bool HasRepMovement { get; } = hasRepMovement;
    public VectorQuantization LocationQuantizationLevel { get; } = locationQuantizationLevel;
    public RotatorQuantization RotationQuantizationLevel { get; } = rotationQuantizationLevel;
    public VectorQuantization VelocityQuantizationLevel { get; } = velocityQuantizationLevel;
    public Type? ArrayElementType { get; } = arrayElementType;
    public object? DefaultValue { get; } = defaultValue;
    public Action<INetFieldExportGroup, object?>? Setter { get; } = setter;
    public Func<INetFieldExportGroup, NetBitReader, bool>? ReadAndSet { get; } = readAndSet;
    public Action<INetFieldExportGroup>? ResetAction { get; } = resetAction;
}

/// <summary>
/// Compile-time generated metadata for a <c>[NetFieldExportRPC]</c> property on a ClassNetCache type.
/// </summary>
public sealed class GeneratedClassNetCachePropertyMetadata(
    string propertyName,
    Type propertyType,
    string name,
    string pathName,
    bool enablePropertyChecksum,
    bool isFunction,
    bool isCustomStruct)
{
    public string PropertyName { get; } = propertyName;
    public Type PropertyType { get; } = propertyType;
    public string Name { get; } = name;
    public string PathName { get; } = pathName;
    public bool EnablePropertyChecksum { get; } = enablePropertyChecksum;
    public bool IsFunction { get; } = isFunction;
    public bool IsCustomStruct { get; } = isCustomStruct;
}
