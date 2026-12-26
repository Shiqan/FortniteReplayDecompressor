using Microsoft.Extensions.DependencyInjection;
using OozSharp.Contracts;
using OozSharp.Exceptions;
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

    [Fact]
    public void DecompressEmptyInputWithZeroSizeReturnsEmpty()
    {
        var kraken = new Kraken();
        var result = kraken.Decompress(ReadOnlySpan<byte>.Empty, 0);
        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void DecompressEmptyInputWithPositiveSizeThrowsDecoderException()
    {
        var kraken = new Kraken();
        Assert.Throws<DecoderException>(() => kraken.Decompress(ReadOnlySpan<byte>.Empty, 10));
    }
}
