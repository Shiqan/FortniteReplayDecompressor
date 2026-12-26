using FortniteReplayReader;
using FortniteReplayReader.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Unreal.Core;
using Unreal.Core.Contracts;
using Unreal.Encryption.Contracts;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering Fortnite replay reading services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class FortniteReplayReaderServiceCollectionExtensions
{
    /// <summary>
    /// Registers thread-safe singleton <see cref="IFortniteReplayReader"/> and <see cref="ReplayReader"/> services along with
    /// all required Unreal Engine core, encryption, decompression, and Fortnite NetField export types.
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
        services.TryAddSingleton(sp => new ReplayReader(
            sp.GetRequiredService<INetFieldTypeRegistry>(),
            sp.GetRequiredService<IOodleDecompressor>(),
            sp.GetRequiredService<IReplayDecryptor>(),
            sp.GetRequiredService<IOptions<ReplayReaderOptions>>(),
            sp.GetService<ILogger<ReplayReader>>(),
            () => sp.GetRequiredService<IFortniteReplayBuilder>()));
        services.TryAddSingleton<IFortniteReplayReader>(sp => sp.GetRequiredService<ReplayReader>());
        services.TryAddSingleton<IReplayReader<FortniteReplayReader.Models.FortniteReplay>>(
            sp => sp.GetRequiredService<ReplayReader>());

        return services;
    }
}
