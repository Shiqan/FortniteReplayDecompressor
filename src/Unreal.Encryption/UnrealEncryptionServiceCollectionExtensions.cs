using Microsoft.Extensions.DependencyInjection.Extensions;
using Unreal.Encryption;
using Unreal.Encryption.Contracts;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering Unreal.Encryption services with an <see cref="IServiceCollection"/>.
/// </summary>
public static class UnrealEncryptionServiceCollectionExtensions
{
    /// <summary>
    /// Adds Unreal.Encryption decompression and decryption services to the specified <see cref="IServiceCollection"/>.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <returns>The same service collection so multiple calls can be chained.</returns>
    public static IServiceCollection AddUnrealEncryption(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOozSharp();
        services.TryAddSingleton<IOodleDecompressor, OodleDecompressor>();
        services.TryAddSingleton<IReplayDecryptor, AesReplayDecryptor>();

        return services;
    }
}
