using Microsoft.Extensions.DependencyInjection.Extensions;
using OozSharp;
using OozSharp.Contracts;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for registering OozSharp services with an <see cref="IServiceCollection"/>.
/// </summary>
public static class OozSharpServiceCollectionExtensions
{
    /// <summary>
    /// Adds OozSharp decompression services to the specified <see cref="IServiceCollection"/>.
    /// </summary>
    /// <param name="services">The service collection to add services to.</param>
    /// <returns>The same service collection so multiple calls can be chained.</returns>
    public static IServiceCollection AddOozSharp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IKrakenDecompressor, Kraken>();

        return services;
    }
}
