using Microsoft.Extensions.DependencyInjection;
using OozSharp.Contracts;
using Xunit;

namespace OozSharp.Test;

public sealed class OozSharpServiceCollectionExtensionsTest
{
    [Fact]
    public void AddOozSharpRegistersKrakenAsSingleton()
    {
        var services = new ServiceCollection();
        services.AddOozSharp();

        using var provider = services.BuildServiceProvider();
        var decompressor1 = provider.GetRequiredService<IKrakenDecompressor>();
        var decompressor2 = provider.GetRequiredService<IKrakenDecompressor>();

        Assert.IsType<Kraken>(decompressor1);
        Assert.Same(decompressor1, decompressor2);
    }
}
