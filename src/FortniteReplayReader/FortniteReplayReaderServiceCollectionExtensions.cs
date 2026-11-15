using FortniteReplayReader;
using FortniteReplayReader.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Unreal.Core;
using Unreal.Core.Contracts;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering Fortnite replay reading services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class FortniteReplayReaderServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IFortniteReplayReader"/>, <see cref="ReplayReader"/>, and all required Unreal Engine core,
    /// encryption, decompression, and Fortnite NetField export types.
    /// </summary>
    /// <param name="services">The dependency injection service collection.</param>
    /// <param name="configureOptions">Optional delegate to configure <see cref="ReplayReaderOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance for chaining.</returns>
    public static IServiceCollection AddFortniteReplayReader(
        this IServiceCollection services,
        Action<ReplayReaderOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddUnrealCore(configureOptions);
        services.AddUnrealEncryption();
        services.AddTypesFromAssembly(typeof(ReplayReader).Assembly);

        services.TryAddTransient<IFortniteReplayBuilder, FortniteReplayBuilder>();
        services.TryAddTransient<ReplayReader>();
        services.TryAddTransient<IFortniteReplayReader>(sp => sp.GetRequiredService<ReplayReader>());
        services.TryAddTransient<IReplayReader<FortniteReplayReader.Models.FortniteReplay>>(
            sp => sp.GetRequiredService<ReplayReader>());

        return services;
    }
}
