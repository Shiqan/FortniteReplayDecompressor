using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Unreal.Core.Attributes;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Compiles and caches immutable reflection metadata and constructors for registered net-field export groups and <see cref="IProperty"/> types.
/// </summary>
public sealed class NetFieldTypeRegistry : INetFieldTypeRegistry
{
    private readonly HashSet<Type> _registeredTypes;
    private readonly HashSet<Type> _ignoredTypes;
    private readonly HashSet<string> _playerControllerGroups = [];
    private readonly HashSet<Type> _propertyTypes = [];

    internal KeyList<string, NetFieldGroupInfo> NetFieldGroups { get; } = new();
    internal List<(string Prefix, NetFieldGroupInfo Info)> PrefixGroups { get; } = [];
    internal Dictionary<string, ClassNetCacheInfo> ClassNetCacheToNetFieldGroup { get; } = [];
    internal Dictionary<Type, RepLayoutCmdType> PrimitiveTypeLayout { get; } = [];
    internal CompiledLinqCache LinqCache { get; } = new();

    /// <inheritdoc />
    public ParseMode ParseMode { get; }

    /// <inheritdoc />
    public IReadOnlySet<Type> RegisteredTypes => _registeredTypes;

    /// <inheritdoc />
    public IReadOnlySet<Type> IgnoredTypes => _ignoredTypes;

    /// <inheritdoc />
    public IReadOnlyCollection<Type> PropertyTypes => _propertyTypes;

    /// <inheritdoc />
    public IReadOnlySet<string> PlayerControllerGroups => _playerControllerGroups;

    [ActivatorUtilitiesConstructor]
    public NetFieldTypeRegistry(
        IOptions<NetFieldRegistryOptions> registryOptions,
        IOptions<ReplayReaderOptions> readerOptions)
        : this(
            (registryOptions ?? throw new ArgumentNullException(nameof(registryOptions))).Value.RegisteredTypes,
            (readerOptions ?? throw new ArgumentNullException(nameof(readerOptions))).Value.ParseMode,
            readerOptions.Value.IgnoredExportGroups)
    {
    }

    public NetFieldTypeRegistry(
        IEnumerable<Type> types,
        ParseMode parseMode,
        IEnumerable<Type>? ignoredTypes = null)
    {
        ArgumentNullException.ThrowIfNull(types);

        ParseMode = parseMode;
        _registeredTypes = new HashSet<Type>(types);
        _ignoredTypes = ignoredTypes is not null ? new HashSet<Type>(ignoredTypes) : [];

        BuildRegistry(_registeredTypes, _ignoredTypes, parseMode);
    }

    /// <summary>
    /// Creates a <see cref="NetFieldTypeRegistry"/> from the eligible types in the specified <paramref name="assemblies"/>.
    /// </summary>
    public static NetFieldTypeRegistry FromAssemblies(
        IEnumerable<Assembly> assemblies,
        ParseMode parseMode = ParseMode.Normal,
        IEnumerable<Type>? ignoredTypes = null)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        var options = new NetFieldRegistryOptions();
        options.AddTypesFromAssemblies(assemblies);
        return new NetFieldTypeRegistry(options.RegisteredTypes, parseMode, ignoredTypes);
    }

    /// <inheritdoc />
    public bool WillReadType(string group)
    {
        if (NetFieldGroups.TryGetValue(group, out _))
        {
            return true;
        }

        if (PrefixGroups.Count == 0 || string.IsNullOrEmpty(group))
        {
            return false;
        }

        foreach (var (prefix, _) in PrefixGroups)
        {
            if (group.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool WillReadClassNetCache(string group) => ClassNetCacheToNetFieldGroup.ContainsKey(group);

    private void BuildRegistry(HashSet<Type> types, HashSet<Type> ignoredTypes, ParseMode mode)
    {
        // Add all NetFieldExportGroups
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<NetFieldExportGroupAttribute>();
            if (attribute is null || ignoredTypes.Contains(type))
            {
                continue;
            }

            if (attribute.MinimalParseMode <= mode)
            {
                var info = new NetFieldGroupInfo
                {
                    Type = type,
                    TypeId = LinqCache.AddExportType(type),
                    GroupIndex = NetFieldGroups.Length,
                };

                NetFieldGroups.Add(attribute.Path, info);
                AddNetFieldInfo(type, info, mode);
            }
        }

        // Add all groups matched by path prefix
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<NetFieldExportGroupPrefixAttribute>();
            if (attribute is null || ignoredTypes.Contains(type))
            {
                continue;
            }

            if (attribute.MinimalParseMode <= mode)
            {
                var info = new NetFieldGroupInfo
                {
                    Type = type,
                    TypeId = LinqCache.AddExportType(type),
                    GroupIndex = NetFieldGroups.Length,
                };

                // Reserve a stable GroupIndex in NetFieldGroups without polluting exact group path lookups.
                NetFieldGroups.Add($"\0__prefix__:{type.FullName ?? attribute.Prefix}", info);
                AddNetFieldInfo(type, info, mode);
                PrefixGroups.Add((attribute.Prefix, info));
            }
        }

        // Add all subgroups
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<NetFieldExportSubGroupAttribute>();
            if (attribute is null)
            {
                continue;
            }

            if (attribute.MinimalParseMode <= mode && NetFieldGroups.TryGetValue(attribute.Path, out var info))
            {
                AddNetFieldInfo(type, info, mode);
            }
        }

        // ClassNetCaches
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<NetFieldExportClassNetCacheAttribute>();
            if (attribute is null)
            {
                continue;
            }

            if (attribute.MinimalParseMode <= mode)
            {
                var info = new ClassNetCacheInfo();
                AddClassNetInfo(type, info);
                ClassNetCacheToNetFieldGroup[attribute.Path] = info;
            }
        }

        // PlayerControllers
        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<PlayerControllerAttribute>();
            if (attribute is not null)
            {
                _playerControllerGroups.Add(attribute.Path);
            }
        }

        // Type layout for dynamic arrays
        PrimitiveTypeLayout[typeof(bool)] = RepLayoutCmdType.PropertyBool;
        PrimitiveTypeLayout[typeof(byte)] = RepLayoutCmdType.PropertyByte;
        PrimitiveTypeLayout[typeof(short)] = RepLayoutCmdType.PropertyInt16;
        PrimitiveTypeLayout[typeof(ushort)] = RepLayoutCmdType.PropertyUInt16;
        PrimitiveTypeLayout[typeof(int)] = RepLayoutCmdType.PropertyInt;
        PrimitiveTypeLayout[typeof(uint)] = RepLayoutCmdType.PropertyUInt32;
        PrimitiveTypeLayout[typeof(ulong)] = RepLayoutCmdType.PropertyUInt64;
        PrimitiveTypeLayout[typeof(float)] = RepLayoutCmdType.PropertyFloat;
        PrimitiveTypeLayout[typeof(double)] = RepLayoutCmdType.PropertyDouble;
        PrimitiveTypeLayout[typeof(string)] = RepLayoutCmdType.PropertyString;
        PrimitiveTypeLayout[typeof(FVector)] = RepLayoutCmdType.PropertyVector;
        PrimitiveTypeLayout[typeof(FVector2D)] = RepLayoutCmdType.PropertyVector2D;
        PrimitiveTypeLayout[typeof(FRotator)] = RepLayoutCmdType.PropertyRotator;
        PrimitiveTypeLayout[typeof(FRepMovement)] = RepLayoutCmdType.RepMovement;
        PrimitiveTypeLayout[typeof(object)] = RepLayoutCmdType.Ignore;

        // Always register built-in Unreal.Core IProperty types so core array/property deserialization works even with narrow type registration.
        RegisterPropertyTypes(typeof(NetFieldTypeRegistry).Assembly.GetTypes());

        // Allows deserializing type arrays (index assignment avoids duplicate issues when a type also implements INetFieldExportGroup)
        RegisterPropertyTypes(types);
    }

    private void RegisterPropertyTypes(IEnumerable<Type> candidateTypes)
    {
        foreach (var type in candidateTypes)
        {
            if (typeof(IProperty).IsAssignableFrom(type) && !type.IsInterface && !type.IsAbstract)
            {
                PrimitiveTypeLayout[type] = RepLayoutCmdType.Property;
                _propertyTypes.Add(type);
            }
        }
    }

    private void AddNetFieldInfo(Type type, NetFieldGroupInfo info, ParseMode mode)
    {
        foreach (var property in type.GetProperties())
        {
            var netFieldExportAttribute = property.GetCustomAttribute<NetFieldExportAttribute>();
            var handleAttribute = property.GetCustomAttribute<NetFieldExportHandleAttribute>();

            if (netFieldExportAttribute is null && handleAttribute is null)
            {
                continue;
            }

            if (netFieldExportAttribute?.MinimalParseMode is not null && netFieldExportAttribute.MinimalParseMode > mode)
            {
                continue;
            }

            if (handleAttribute?.MinimalParseMode is not null && handleAttribute.MinimalParseMode > mode)
            {
                continue;
            }

            int? elementTypeId = null;
            if (property.PropertyType.IsArray)
            {
                var elementType = property.PropertyType.GetElementType();
                if (elementType is not null && typeof(INetFieldExportGroup).IsAssignableFrom(elementType))
                {
                    elementTypeId = LinqCache.AddExportType(elementType);
                }
            }

            object? defaultValue = null;
            if (property.PropertyType.IsEnum)
            {
                defaultValue = Enum.GetValues(property.PropertyType).Cast<int>().Max();
            }
            else if (property.PropertyType.IsValueType)
            {
                defaultValue = Activator.CreateInstance(property.PropertyType);
            }

            NetFieldAttribute? attribute = (NetFieldAttribute?)netFieldExportAttribute ?? handleAttribute;
            if (attribute is null)
            {
                continue;
            }

            var netFieldInfo = new NetFieldInfo(
                MovementAttribute: property.GetCustomAttribute<RepMovementAttribute>(),
                Attribute: attribute,
                PropertyInfo: property,
                ElementTypeId: elementTypeId,
                DefaultValue: defaultValue);

            if (netFieldExportAttribute is not null)
            {
                info.Properties.Add(netFieldExportAttribute.Name, netFieldInfo);
            }
            else if (handleAttribute is not null)
            {
                info.UsesHandles = true;
                info.Handles[handleAttribute.Handle] = netFieldInfo;
            }
        }
    }

    private static void AddClassNetInfo(Type type, ClassNetCacheInfo info)
    {
        foreach (var property in type.GetProperties())
        {
            var structAttribute = property.GetCustomAttribute<NetFieldExportRPCAttribute>();
            if (structAttribute is not null)
            {
                info.Properties[structAttribute.Name] = new ClassNetCachePropertyInfo(
                    PropertyInfo: property,
                    Name: structAttribute.Name,
                    PathName: structAttribute.PathName,
                    EnablePropertyChecksum: structAttribute.EnablePropertyChecksum,
                    IsFunction: structAttribute.IsFunction,
                    IsCustomStruct: structAttribute.CustomStruct);
            }
        }
    }

    /// <summary>
    /// https://codeblog.jonskeet.uk/2008/08/09/making-reflection-fly-and-exploring-delegates/
    /// </summary>
    internal static Action<INetFieldExportGroup, object?> CreateSetter(PropertyInfo propertyInfo)
    {
        var declaringType = propertyInfo.DeclaringType
            ?? throw new InvalidOperationException($"Property '{propertyInfo.Name}' has no declaring type.");

        var field = declaringType.GetField($"<{propertyInfo.Name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Property '{declaringType.FullName}.{propertyInfo.Name}' must be an auto-property with a backing field.");

        var methodName = $"{field.ReflectedType?.FullName}.set_{field.Name}";
        var setterMethod = new DynamicMethod(methodName, null, [typeof(INetFieldExportGroup), typeof(object)], true);
        var gen = setterMethod.GetILGenerator();

        if (field.IsStatic)
        {
            gen.Emit(OpCodes.Ldarg_1);
            gen.Emit(OpCodes.Stsfld, field);
        }
        else
        {
            gen.Emit(OpCodes.Ldarg_0);
            gen.Emit(OpCodes.Ldarg_1);
            gen.Emit(OpCodes.Unbox_Any, field.FieldType);
            gen.Emit(OpCodes.Stfld, field);
        }

        gen.Emit(OpCodes.Ret);

        return (Action<INetFieldExportGroup, object?>)setterMethod.CreateDelegate(typeof(Action<INetFieldExportGroup, object?>));
    }

    internal sealed class NetFieldGroupInfo
    {
        public required Type Type { get; init; }
        public required int TypeId { get; init; }
        public required int GroupIndex { get; init; }
        public bool UsesHandles { get; set; }
        public KeyList<string, NetFieldInfo> Properties { get; } = new();
        public Dictionary<uint, NetFieldInfo> Handles { get; } = [];
    }

    internal sealed class NetFieldInfo(
        RepMovementAttribute? MovementAttribute,
        NetFieldAttribute Attribute,
        PropertyInfo PropertyInfo,
        int? ElementTypeId,
        object? DefaultValue)
    {
        private readonly Lazy<Action<INetFieldExportGroup, object?>> _setter =
            new(() => CreateSetter(PropertyInfo), LazyThreadSafetyMode.PublicationOnly);

        public RepMovementAttribute? MovementAttribute { get; } = MovementAttribute;
        public NetFieldAttribute Attribute { get; } = Attribute;
        public PropertyInfo PropertyInfo { get; } = PropertyInfo;
        public int? ElementTypeId { get; } = ElementTypeId;
        public object? DefaultValue { get; } = DefaultValue;
        public Action<INetFieldExportGroup, object?> SetMethod => _setter.Value;
    }

    internal sealed record ClassNetCachePropertyInfo(
        PropertyInfo PropertyInfo,
        string Name,
        string PathName,
        bool EnablePropertyChecksum,
        bool IsFunction,
        bool IsCustomStruct);

    internal sealed class ClassNetCacheInfo
    {
        public Dictionary<string, ClassNetCachePropertyInfo> Properties { get; } = [];
    }
}
