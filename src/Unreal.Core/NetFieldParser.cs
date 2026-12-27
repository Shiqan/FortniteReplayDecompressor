using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Reads properties of ExportGroups using Reflection, Attributes, and <see cref="INetFieldTypeRegistry"/>.
/// </summary>
public sealed class NetFieldParser : INetFieldParser
{
    private readonly INetGuidCache _guidCache;
    private readonly NetFieldTypeRegistry _typeRegistry;
    private readonly SingleInstanceExport[] _objects;
    private readonly Dictionary<string, NetFieldTypeRegistry.NetFieldGroupInfo> _prefixAliases = [];
    private readonly HashSet<string> _noPrefixMatch = [];

    /// <inheritdoc />
    public IReadOnlySet<string> PlayerControllerGroups => _typeRegistry.PlayerControllerGroups;

    internal NetFieldTypeRegistry TypeRegistry => _typeRegistry;

    /// <summary>
    /// Initializes a new instance of <see cref="NetFieldParser"/> using an immutable <see cref="INetFieldTypeRegistry"/>.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public NetFieldParser(INetGuidCache cache, INetFieldTypeRegistry typeRegistry)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(typeRegistry);

        if (typeRegistry is not NetFieldTypeRegistry concreteRegistry)
        {
            throw new ArgumentException($"Expected an instance of {nameof(NetFieldTypeRegistry)}.", nameof(typeRegistry));
        }

        _guidCache = cache;
        _typeRegistry = concreteRegistry;
        _objects = CreateSingleInstanceCache(_typeRegistry);
    }

    /// <summary>
    /// Initializes a new instance of <see cref="NetFieldParser"/> by registering types from the given <paramref name="assembly"/>.
    /// </summary>
    public NetFieldParser(INetGuidCache cache, ParseMode mode, Assembly assembly, IReadOnlySet<Type>? ignoredTypes = null)
        : this(cache, NetFieldTypeRegistry.FromAssemblies([assembly ?? throw new ArgumentNullException(nameof(assembly))], mode, ignoredTypes))
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="NetFieldParser"/> using an explicit set of <paramref name="types"/>.
    /// </summary>
    public NetFieldParser(INetGuidCache cache, ParseMode mode, IEnumerable<Type> types, IReadOnlySet<Type>? ignoredTypes = null)
        : this(cache, new NetFieldTypeRegistry(types ?? throw new ArgumentNullException(nameof(types)), mode, ignoredTypes))
    {
    }

    private static SingleInstanceExport[] CreateSingleInstanceCache(NetFieldTypeRegistry registry)
    {
        var objects = new SingleInstanceExport[registry.LinqCache.TotalTypes];
        foreach (var group in registry.NetFieldGroups.ToDictionary(k => k, v => v).Values)
        {
            objects[group.TypeId] = new SingleInstanceExport(registry.LinqCache.CreateObject(group.TypeId));
        }

        return objects;
    }

    /// <summary>
    /// Returns whether the specified <paramref name="group"/> is registered to be parsed.
    /// </summary>
    public bool WillReadType(string group) => TryGetGroup(group, out _);

    /// <summary>
    /// Returns whether the specified ClassNetCache <paramref name="group"/> is registered to be parsed.
    /// </summary>
    public bool WillReadClassNetCache(string group) => _typeRegistry.WillReadClassNetCache(group);

    /// <inheritdoc />
    public bool TryGetClassNetCacheProperty(string property, string group, out ClassNetCachePropertyMetadata metadata)
    {
        if (TryGetClassNetCachePropertyInfo(property, group, out var info))
        {
            metadata = new ClassNetCachePropertyMetadata(
                info.Name,
                info.PathName,
                info.EnablePropertyChecksum,
                info.IsFunction,
                info.IsCustomStruct);
            return true;
        }

        metadata = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetClassNetCachePropertyCached(
        NetFieldExport export,
        string group,
        [NotNullWhen(true)] out NetFieldTypeRegistry.ClassNetCachePropertyInfo? info)
    {
        if (ReferenceEquals(export.CachedClassNetRegistry, _typeRegistry))
        {
            info = export.CachedClassNetProperty;
            return info is not null;
        }

        if (_typeRegistry.ClassNetCacheToNetFieldGroup.TryGetValue(group, out var groupInfo)
            && groupInfo.Properties.TryGetValue(export.Name, out info))
        {
            export.CachedClassNetRegistry = _typeRegistry;
            export.CachedClassNetProperty = info;
            return true;
        }

        export.CachedClassNetRegistry = _typeRegistry;
        export.CachedClassNetProperty = null;
        info = null;
        return false;
    }

    internal bool TryGetClassNetCachePropertyInfo(
        string property,
        string group,
        [NotNullWhen(true)] out NetFieldTypeRegistry.ClassNetCachePropertyInfo? info)
    {
        if (_typeRegistry.ClassNetCacheToNetFieldGroup.TryGetValue(group, out var groupInfo))
        {
            return groupInfo.Properties.TryGetValue(property, out info);
        }

        info = null;
        return false;
    }

    /// <inheritdoc />
    public bool ReadField(INetFieldExportGroup obj, NetFieldExport export, uint handle, NetFieldExportGroup exportGroup, NetBitReader netBitReader, bool singleInstance = true)
    {
        if (export.PropertyId == -2 || exportGroup.GroupId == -2)
        {
            return false;
        }

        if (exportGroup.GroupId == -1)
        {
            if (!TryGetGroup(exportGroup.PathName, out var resolvedGroup))
            {
                exportGroup.GroupId = -2;
                return false;
            }

            exportGroup.GroupId = resolvedGroup.GroupIndex;
        }

        var netGroupInfo = _typeRegistry.NetFieldGroups[exportGroup.GroupId];
        var netFieldInfo = ResolveFieldInfo(export, handle, netGroupInfo);
        if (netFieldInfo is null)
        {
            return false;
        }

        SetType(obj, netFieldInfo, netGroupInfo, exportGroup, netBitReader, singleInstance);
        return true;
    }

    internal bool ReadFieldDirect(
        INetFieldExportGroup obj,
        NetFieldExport export,
        uint handle,
        NetFieldExportGroup exportGroup,
        NetFieldTypeRegistry.NetFieldGroupInfo netGroupInfo,
        List<NetFieldTypeRegistry.NetFieldInfo> changedProperties,
        NetBitReader netBitReader)
    {
        var netFieldInfo = ResolveFieldInfo(export, handle, netGroupInfo);
        if (netFieldInfo is null)
        {
            return false;
        }

        if (netFieldInfo.ReadAndSet is { } readAndSet)
        {
            if (readAndSet(obj, netBitReader))
            {
                changedProperties.Add(netFieldInfo);
            }

            return true;
        }

        SetType(obj, netFieldInfo, netGroupInfo, exportGroup, netBitReader, singleInstance: true);
        return true;
    }

    internal void SetTypeDirect(
        INetFieldExportGroup obj,
        NetFieldTypeRegistry.NetFieldInfo netFieldInfo,
        NetFieldTypeRegistry.NetFieldGroupInfo netGroupInfo,
        NetFieldExportGroup exportGroup,
        NetBitReader netBitReader) =>
        SetType(obj, netFieldInfo, netGroupInfo, exportGroup, netBitReader, singleInstance: true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal NetFieldTypeRegistry.NetFieldInfo? ResolveFieldInfo(
        NetFieldExport export,
        uint handle,
        NetFieldTypeRegistry.NetFieldGroupInfo netGroupInfo)
    {
        if (ReferenceEquals(export.CachedRegistry, _typeRegistry) && export.Handle == handle)
        {
            return export.CachedFieldInfo;
        }

        if (export.PropertyId == -2)
        {
            return null;
        }

        NetFieldTypeRegistry.NetFieldInfo? netFieldInfo;
        if (netGroupInfo.UsesHandles)
        {
            if (!netGroupInfo.Handles.TryGetValue(handle, out netFieldInfo))
            {
                if (export.Handle == handle)
                {
                    export.CachedRegistry = _typeRegistry;
                    export.CachedFieldInfo = null;
                }

                return null;
            }
        }
        else
        {
            var propertyIndex = export.PropertyId;
            if (export.PropertyId == -1)
            {
                if (export.Name is null || !netGroupInfo.Properties.TryGetIndex(export.Name, out propertyIndex))
                {
                    export.PropertyId = -2;
                    export.CachedRegistry = _typeRegistry;
                    export.CachedFieldInfo = null;
                    return null;
                }

                export.PropertyId = propertyIndex;
            }

            netFieldInfo = netGroupInfo.Properties[propertyIndex];
        }

        if (export.Handle == handle)
        {
            export.CachedRegistry = _typeRegistry;
            export.CachedFieldInfo = netFieldInfo;
        }

        return netFieldInfo;
    }

    internal bool TryCreateType(
        NetFieldExportGroup group,
        [NotNullWhen(true)] out INetFieldExportGroup? exportGroup,
        [NotNullWhen(true)] out NetFieldTypeRegistry.NetFieldGroupInfo? groupInfo,
        [NotNullWhen(true)] out List<NetFieldTypeRegistry.NetFieldInfo>? changedProperties)
    {
        if (group.GroupId == -2)
        {
            exportGroup = null;
            groupInfo = null;
            changedProperties = null;
            return false;
        }

        if (group.GroupId == -1)
        {
            if (!TryGetGroup(group.PathName, out var resolvedGroup))
            {
                group.GroupId = -2;
                exportGroup = null;
                groupInfo = null;
                changedProperties = null;
                return false;
            }

            group.GroupId = resolvedGroup.GroupIndex;
        }

        groupInfo = _typeRegistry.NetFieldGroups[group.GroupId];
        var cachedEntry = _objects[groupInfo.TypeId];
        exportGroup = ResetCachedEntry(cachedEntry);
        changedProperties = cachedEntry.ChangedProperties;
        return true;
    }

    /// <inheritdoc />
    public INetFieldExportGroup? CreateType(string group)
    {
        if (!TryGetGroup(group, out var exportGroup))
        {
            return null;
        }

        return ResetCachedEntry(_objects[exportGroup.TypeId]);
    }

    /// <inheritdoc />
    public INetFieldExportGroup? CreateType(NetFieldExportGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (group.GroupId == -2)
        {
            return null;
        }

        if (group.GroupId == -1)
        {
            if (!TryGetGroup(group.PathName, out var resolvedGroup))
            {
                group.GroupId = -2;
                return null;
            }

            group.GroupId = resolvedGroup.GroupIndex;
        }

        var exportGroup = _typeRegistry.NetFieldGroups[group.GroupId];
        return ResetCachedEntry(_objects[exportGroup.TypeId]);
    }

    internal void Reset()
    {
        for (var i = 0; i < _objects.Length; i++)
        {
            var cachedEntry = _objects[i];
            if (cachedEntry is not null && cachedEntry.ChangedProperties.Count > 0)
            {
                ResetCachedEntry(cachedEntry);
            }
        }
    }

    private static INetFieldExportGroup ResetCachedEntry(SingleInstanceExport cachedEntry)
    {
        var changed = cachedEntry.ChangedProperties;
        var count = changed.Count;
        if (count > 0)
        {
            var instance = cachedEntry.Instance;
            if (count == 1)
            {
                var fieldInfo = changed[0];
                if (fieldInfo.ResetAction is { } resetAction)
                {
                    resetAction(instance);
                }
                else
                {
                    fieldInfo.SetMethod(instance, fieldInfo.DefaultValue);
                }
            }
            else
            {
                for (var i = 0; i < count; i++)
                {
                    var fieldInfo = changed[i];
                    if (fieldInfo.ResetAction is { } resetAction)
                    {
                        resetAction(instance);
                    }
                    else
                    {
                        fieldInfo.SetMethod(instance, fieldInfo.DefaultValue);
                    }
                }
            }

            changed.Clear();
        }

        return cachedEntry.Instance;
    }

    /// <inheritdoc />
    public IProperty? CreatePropertyType(string group, string propertyName)
    {
        if (_typeRegistry.ClassNetCacheToNetFieldGroup.TryGetValue(group, out var groupInfo) &&
            groupInfo.Properties.TryGetValue(propertyName, out var fieldInfo))
        {
            return CreatePropertyInstance(fieldInfo.PropertyType);
        }

        return null;
    }

    private IProperty CreatePropertyInstance(Type propertyType)
    {
        if (propertyType == typeof(DebuggingObject))
        {
            return new DebuggingObject(_typeRegistry.PropertyTypes);
        }

        return _typeRegistry.LinqCache.CreatePropertyObject(propertyType);
    }

    private bool TryGetGroup(string group, [NotNullWhen(true)] out NetFieldTypeRegistry.NetFieldGroupInfo? info)
    {
        if (_typeRegistry.NetFieldGroups.TryGetValue(group, out info))
        {
            return true;
        }

        if (_prefixAliases.TryGetValue(group, out info))
        {
            return true;
        }

        return TryAddPrefixAlias(group, out info);
    }

    private bool TryAddPrefixAlias(string group, [NotNullWhen(true)] out NetFieldTypeRegistry.NetFieldGroupInfo? info)
    {
        if (_typeRegistry.PrefixGroups.Count == 0 || string.IsNullOrEmpty(group) || _noPrefixMatch.Contains(group))
        {
            info = null;
            return false;
        }

        foreach (var (prefix, groupInfo) in _typeRegistry.PrefixGroups)
        {
            if (group.StartsWith(prefix, StringComparison.Ordinal))
            {
                _prefixAliases[group] = groupInfo;
                info = groupInfo;
                return true;
            }
        }

        _noPrefixMatch.Add(group);
        info = null;
        return false;
    }

    private void SetType(
        INetFieldExportGroup obj,
        NetFieldTypeRegistry.NetFieldInfo netFieldInfo,
        NetFieldTypeRegistry.NetFieldGroupInfo groupInfo,
        NetFieldExportGroup exportGroup,
        NetBitReader netBitReader,
        bool singleInstance)
    {
        if (netFieldInfo.ReadAndSet is { } readAndSet)
        {
            if (readAndSet(obj, netBitReader) && singleInstance)
            {
                _objects[groupInfo.TypeId].ChangedProperties.Add(netFieldInfo);
            }

            return;
        }

        var data = netFieldInfo.Attribute.Type switch
        {
            RepLayoutCmdType.DynamicArray => ReadArrayField(exportGroup, netFieldInfo, groupInfo, netBitReader),
            RepLayoutCmdType.RepMovement => netFieldInfo.MovementAttribute != null
                ? netBitReader.SerializeRepMovement(
                    locationQuantizationLevel: netFieldInfo.MovementAttribute.LocationQuantizationLevel,
                    rotationQuantizationLevel: netFieldInfo.MovementAttribute.RotationQuantizationLevel,
                    velocityQuantizationLevel: netFieldInfo.MovementAttribute.VelocityQuantizationLevel)
                // TODO: support custom FEngineNetworkCustomVersion::Guid
                : netBitReader.SerializeDefaultRepMovement(),
            _ => ReadDataType(netFieldInfo.Attribute.Type, netBitReader, netFieldInfo.PropertyType),
        };

        if (data != null && !netBitReader.IsError)
        {
            if (singleInstance)
            {
                _objects[groupInfo.TypeId].ChangedProperties.Add(netFieldInfo);
            }

            netFieldInfo.SetMethod(obj, data);
        }
    }

    private object? ReadDataType(RepLayoutCmdType replayout, NetBitReader netBitReader, Type objectType)
    {
        object? data = null;

        switch (replayout)
        {
            case RepLayoutCmdType.Property:
                var property = CreatePropertyInstance(objectType);
                property.Serialize(netBitReader);
                (property as IResolvable)?.Resolve(_guidCache);
                data = property;
                break;
            case RepLayoutCmdType.PropertyBool:
                data = netBitReader.SerializePropertyBool();
                break;
            case RepLayoutCmdType.PropertyName:
                data = netBitReader.SerializePropertyName();
                break;
            case RepLayoutCmdType.PropertyFloat:
                data = netBitReader.SerializePropertyFloat();
                break;
            case RepLayoutCmdType.PropertyDouble:
                data = netBitReader.SerializePropertyDouble();
                break;
            case RepLayoutCmdType.PropertyNativeBool:
                data = netBitReader.SerializePropertyNativeBool();
                break;
            case RepLayoutCmdType.PropertyNetId:
                data = netBitReader.SerializePropertyNetId();
                break;
            case RepLayoutCmdType.PropertyObject:
                data = netBitReader.SerializePropertyObject();
                break;
            case RepLayoutCmdType.PropertyWeakObject:
                data = netBitReader.SerializePropertyWeakObject();
                break;
            case RepLayoutCmdType.PropertyInterface:
                data = netBitReader.SerializePropertyInterface();
                break;
            case RepLayoutCmdType.PropertyPlane:
                data = netBitReader.SerializePropertyPlane();
                break;
            case RepLayoutCmdType.PropertyRotator:
                data = netBitReader.SerializePropertyRotator();
                break;
            case RepLayoutCmdType.PropertyQuat:
                data = netBitReader.SerializePropertyQuat();
                break;
            case RepLayoutCmdType.PropertyString:
                data = netBitReader.SerializePropertyString();
                break;
            case RepLayoutCmdType.PropertyVector10:
                data = netBitReader.SerializePropertyVector10();
                break;
            case RepLayoutCmdType.PropertyVector100:
                data = netBitReader.SerializePropertyVector100();
                break;
            case RepLayoutCmdType.PropertyVectorNormal:
                data = netBitReader.SerializePropertyVectorNormal();
                break;
            case RepLayoutCmdType.PropertyVectorQ:
                data = netBitReader.SerializePropertyQuantizedVector(VectorQuantization.RoundWholeNumber);
                break;
            case RepLayoutCmdType.RepMovement:
                data = netBitReader.SerializeRepMovement();
                break;
            case RepLayoutCmdType.Enum:
                data = netBitReader.SerializePropertyEnum();
                break;
            // TODO Auto generation fix to handle 1-8 bits
            case RepLayoutCmdType.PropertyByte:
                data = netBitReader.ReadByte();
                break;
            case RepLayoutCmdType.PropertyInt:
                data = netBitReader.ReadInt32();
                break;
            case RepLayoutCmdType.PropertyInt16:
                data = netBitReader.ReadInt16();
                break;
            case RepLayoutCmdType.PropertyUInt64:
                data = netBitReader.ReadUInt64();
                break;
            case RepLayoutCmdType.PropertyUInt16:
                data = netBitReader.ReadUInt16();
                break;
            case RepLayoutCmdType.PropertyUInt32:
                data = netBitReader.ReadUInt32();
                break;
            case RepLayoutCmdType.PropertyVector:
                data = netBitReader.SerializePropertyVector();
                break;
            case RepLayoutCmdType.PropertyVector2D:
                data = netBitReader.SerializePropertyVector2D();
                break;
            default:
                netBitReader.Seek(netBitReader.GetBitsLeft(), SeekOrigin.Current);
                break;
        }

        return data;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L3141
    /// </summary>
    private Array? ReadArrayField(
        NetFieldExportGroup netfieldExportGroup,
        NetFieldTypeRegistry.NetFieldInfo fieldInfo,
        NetFieldTypeRegistry.NetFieldGroupInfo groupInfo,
        NetBitReader netBitReader)
    {
        var arrayIndexes = netBitReader.ReadIntPacked();

        var elementType = fieldInfo.PropertyType.GetElementType();
        if (elementType is null)
        {
            return null;
        }

        var replayout = RepLayoutCmdType.Ignore;
        var isGroupType = elementType == groupInfo.Type || elementType == groupInfo.Type.BaseType;
        NetFieldTypeRegistry.NetFieldGroupInfo? activeGroupInfo = groupInfo;

        if (!isGroupType)
        {
            activeGroupInfo = null;

            if (!_typeRegistry.PrimitiveTypeLayout.TryGetValue(elementType, out replayout) ||
                replayout == RepLayoutCmdType.Ignore)
            {
                return null;
            }
        }

        var arr = Array.CreateInstance(elementType, arrayIndexes);

        while (true)
        {
            var index = netBitReader.ReadIntPacked();

            if (index == 0)
            {
                // At this point, the 0 either signifies:
                // An array terminator, at which point we're done.
                // An array element terminator, which could happen if the array had tailing elements removed.
                if (netBitReader.GetBitsLeft() == 8)
                {
                    // We have bits left over, so see if its the Array Terminator.
                    // This should be 0
                    var terminator = netBitReader.ReadIntPacked();

                    if (terminator != 0x00)
                    {
                        return arr;
                    }
                }

                return arr;
            }

            // Shift all indexes down since 0 represents null handle
            index--;

            if (index >= arrayIndexes)
            {
                return arr;
            }

            object? data = null;

            if (isGroupType && fieldInfo.ElementTypeId is int elementTypeId)
            {
                data = _typeRegistry.LinqCache.CreateObject(elementTypeId);
            }

            while (true)
            {
                var handle = netBitReader.ReadIntPacked();

                if (handle == 0)
                {
                    break;
                }

                handle--;

                if (netfieldExportGroup.NetFieldExportsLength < handle)
                {
                    return arr;
                }

                var export = netfieldExportGroup.NetFieldExports[handle];
                var numBits = netBitReader.ReadIntPacked();

                if (numBits == 0)
                {
                    continue;
                }

                if (export == null)
                {
                    netBitReader.SkipBits((int)numBits);
                    continue;
                }

                try
                {
                    netBitReader.SetTempEnd((int)numBits, FBitArchiveEndIndex.READ_ARRAY_FIELD);

                    if (activeGroupInfo is not null && data is INetFieldExportGroup nestedGroup)
                    {
                        ReadField(nestedGroup, export, handle, netfieldExportGroup, netBitReader, singleInstance: false);
                    }
                    else
                    {
                        data = ReadDataType(replayout, netBitReader, elementType);
                    }
                }
                finally
                {
                    netBitReader.RestoreTempEnd(FBitArchiveEndIndex.READ_ARRAY_FIELD);
                }
            }

            arr.SetValue(data, index);
        }
    }

    private sealed class SingleInstanceExport(INetFieldExportGroup instance)
    {
        internal INetFieldExportGroup Instance { get; } = instance;
        internal List<NetFieldTypeRegistry.NetFieldInfo> ChangedProperties { get; } = [];
    }
}
