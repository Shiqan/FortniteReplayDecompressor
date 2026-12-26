using System.Reflection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Unreal.Core;
using Unreal.Core.Contracts;
using Unreal.Core.Models;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering Unreal.Core replay reading services and net-field types with an <see cref="IServiceCollection"/>.
/// </summary>
public static class UnrealCoreServiceCollectionExtensions
{
    /// <summary>
    /// Adds core Unreal replay parsing services and registers built-in types from the <c>Unreal.Core</c> assembly.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <param name="configureOptions">Optional delegate to configure <see cref="ReplayReaderOptions"/>.</param>
    /// <returns>The same service collection so multiple calls can be chained.</returns>
    public static IServiceCollection AddUnrealCore(
        this IServiceCollection services,
        Action<ReplayReaderOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<ReplayReaderOptions>();
        services.AddOptions<NetFieldRegistryOptions>();

        if (configureOptions is not null)
        {
            services.Configure(configureOptions);
        }

        services.AddTypesFromAssembly(typeof(ReplayReader<>).Assembly);

        services.TryAddSingleton<INetFieldTypeRegistry, NetFieldTypeRegistry>();
        services.TryAddTransient<INetGuidCache, NetGuidCache>();
        services.TryAddTransient<INetFieldParser, NetFieldParser>();

        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="T"/> for net-field deserialization.
    /// </summary>
    public static IServiceCollection AddType<T>(this IServiceCollection services) =>
        services.AddType(typeof(T));

    /// <summary>
    /// Registers <paramref name="type"/> for net-field deserialization.
    /// </summary>
    public static IServiceCollection AddType(this IServiceCollection services, Type type)
    {
        ArgumentNullException.ThrowIfNull(services);
        NetFieldRegistryOptions.ValidateType(type);

        services.Configure<NetFieldRegistryOptions>(options => options.AddType(type));
        return services;
    }

    /// <summary>
    /// Registers the specified net-field export or property <paramref name="types"/>.
    /// </summary>
    public static IServiceCollection AddTypes(this IServiceCollection services, params Type[] types) =>
        services.AddTypes((IEnumerable<Type>)types);

    /// <summary>
    /// Registers the specified net-field export or property <paramref name="types"/>.
    /// </summary>
    public static IServiceCollection AddTypes(this IServiceCollection services, IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(types);

        var snapshot = types.ToArray();
        foreach (var type in snapshot)
        {
            NetFieldRegistryOptions.ValidateType(type, nameof(types));
        }

        services.Configure<NetFieldRegistryOptions>(options => options.AddTypes(snapshot));
        return services;
    }

    /// <summary>
    /// Scans <paramref name="assembly"/> and registers all eligible export and property types.
    /// </summary>
    public static IServiceCollection AddTypesFromAssembly(this IServiceCollection services, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assembly);

        services.Configure<NetFieldRegistryOptions>(options => options.AddTypesFromAssembly(assembly));
        return services;
    }

    /// <summary>
    /// Scans <paramref name="assemblies"/> and registers all eligible export and property types.
    /// </summary>
    public static IServiceCollection AddTypesFromAssemblies(this IServiceCollection services, params Assembly[] assemblies) =>
        services.AddTypesFromAssemblies((IEnumerable<Assembly>)assemblies);

    /// <summary>
    /// Scans <paramref name="assemblies"/> and registers all eligible export and property types.
    /// </summary>
    public static IServiceCollection AddTypesFromAssemblies(this IServiceCollection services, IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assemblies);

        var snapshot = assemblies.ToArray();
        foreach (var assembly in snapshot)
        {
            ArgumentNullException.ThrowIfNull(assembly, nameof(assemblies));
        }

        services.Configure<NetFieldRegistryOptions>(options => options.AddTypesFromAssemblies(snapshot));
        return services;
    }

    /// <summary>
    /// Scans the assembly containing <typeparamref name="T"/> and registers all eligible export and property types.
    /// </summary>
    public static IServiceCollection AddTypesFromAssemblyContaining<T>(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Configure<NetFieldRegistryOptions>(static options => options.AddTypesFromAssemblyContaining<T>());
        return services;
    }

    /// <summary>
    /// Excludes <typeparamref name="T"/> from net-field parsing.
    /// </summary>
    public static IServiceCollection IgnoreExportGroup<T>(this IServiceCollection services) where T : INetFieldExportGroup =>
        services.IgnoreExportGroup(typeof(T));

    /// <summary>
    /// Excludes <paramref name="type"/> from net-field parsing.
    /// </summary>
    public static IServiceCollection IgnoreExportGroup(this IServiceCollection services, Type type)
    {
        ArgumentNullException.ThrowIfNull(services);
        ReplayReaderOptions.ValidateIgnoredExportGroup(type);

        services.Configure<ReplayReaderOptions>(options => options.IgnoreExportGroup(type));
        return services;
    }

    /// <summary>
    /// Excludes the specified export group <paramref name="types"/> from net-field parsing.
    /// </summary>
    public static IServiceCollection IgnoreExportGroups(this IServiceCollection services, params Type[] types) =>
        services.IgnoreExportGroups((IEnumerable<Type>)types);

    /// <summary>
    /// Excludes the specified export group <paramref name="types"/> from net-field parsing.
    /// </summary>
    public static IServiceCollection IgnoreExportGroups(this IServiceCollection services, IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(types);

        var snapshot = types.ToArray();
        foreach (var type in snapshot)
        {
            ReplayReaderOptions.ValidateIgnoredExportGroup(type, nameof(types));
        }

        services.Configure<ReplayReaderOptions>(options => options.IgnoreExportGroups(snapshot));
        return services;
    }
}
