using System.Reflection;
using Unreal.Core.Attributes;
using Unreal.Core.Contracts;

namespace Unreal.Core;

/// <summary>
/// Holds explicitly registered net-field export groups, ClassNetCaches, and <see cref="IProperty"/> types.
/// </summary>
public sealed class NetFieldRegistryOptions
{
    /// <summary>
    /// Gets the registered types that participate in net-field deserialization.
    /// </summary>
    public ISet<Type> RegisteredTypes { get; } = new HashSet<Type>();

    /// <summary>
    /// Registers <typeparamref name="T"/> for net-field deserialization.
    /// </summary>
    public NetFieldRegistryOptions AddType<T>() => AddType(typeof(T));

    /// <summary>
    /// Registers <paramref name="type"/> for net-field deserialization.
    /// </summary>
    public NetFieldRegistryOptions AddType(Type type)
    {
        ValidateType(type);
        RegisteredTypes.Add(type);
        return this;
    }

    /// <summary>
    /// Registers multiple types for net-field deserialization.
    /// </summary>
    public NetFieldRegistryOptions AddTypes(params Type[] types) => AddTypes((IEnumerable<Type>)types);

    /// <summary>
    /// Registers multiple types for net-field deserialization.
    /// </summary>
    public NetFieldRegistryOptions AddTypes(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);

        foreach (var type in types)
        {
            AddType(type);
        }

        return this;
    }

    /// <summary>
    /// Scans <paramref name="assembly"/> and registers all eligible export and property types.
    /// </summary>
    public NetFieldRegistryOptions AddTypesFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        foreach (var type in assembly.GetTypes())
        {
            if (IsRegistrableType(type))
            {
                RegisteredTypes.Add(type);
            }
        }

        return this;
    }

    /// <summary>
    /// Scans <paramref name="assemblies"/> and registers all eligible export and property types.
    /// </summary>
    public NetFieldRegistryOptions AddTypesFromAssemblies(params Assembly[] assemblies) =>
        AddTypesFromAssemblies((IEnumerable<Assembly>)assemblies);

    /// <summary>
    /// Scans <paramref name="assemblies"/> and registers all eligible export and property types.
    /// </summary>
    public NetFieldRegistryOptions AddTypesFromAssemblies(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        foreach (var assembly in assemblies)
        {
            AddTypesFromAssembly(assembly);
        }

        return this;
    }

    /// <summary>
    /// Scans the assembly containing <typeparamref name="T"/> and registers all eligible export and property types.
    /// </summary>
    public NetFieldRegistryOptions AddTypesFromAssemblyContaining<T>() => AddTypesFromAssembly(typeof(T).Assembly);

    internal static void ValidateType(Type type, string paramName = "type")
    {
        ArgumentNullException.ThrowIfNull(type, paramName);

        if (!IsRegistrableType(type))
        {
            throw new ArgumentException(
                $"Type '{type.FullName}' must be a concrete type implementing {nameof(INetFieldExportGroup)} or {nameof(IProperty)}, or decorated with a NetField attribute.",
                paramName);
        }
    }

    internal static bool IsRegistrableType(Type type) =>
        !type.IsInterface &&
        !type.IsAbstract &&
        (typeof(INetFieldExportGroup).IsAssignableFrom(type) ||
         typeof(IProperty).IsAssignableFrom(type) ||
         type.IsDefined(typeof(NetFieldExportGroupAttribute), inherit: false) ||
         type.IsDefined(typeof(NetFieldExportGroupPrefixAttribute), inherit: false) ||
         type.IsDefined(typeof(NetFieldExportSubGroupAttribute), inherit: false) ||
         type.IsDefined(typeof(NetFieldExportClassNetCacheAttribute), inherit: false) ||
         type.IsDefined(typeof(PlayerControllerAttribute), inherit: false));
}
