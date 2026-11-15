using OozSharp.Exceptions;
using Unreal.Encryption.Contracts;
using Xunit;

namespace Unreal.Encryption.Test;

public sealed class OodleDecompressTest
{
    private readonly IOodleDecompressor _decompressor = new OodleDecompressor();

    [Theory]
    [InlineData(@"CompressedChunk/compressed-chunk-0.dump", 405273)]
    [InlineData(@"CompressedChunk/compressed-chunk-1.dump", 393295)]
    public void DecompressTest(string data, int decompressedSize)
    {
        var compressedBuffer = File.ReadAllBytes(data);
        var result = _decompressor.DecompressReplayData(compressedBuffer, decompressedSize);
        Assert.Equal(decompressedSize, result.Length);
    }

    [Theory]
    [InlineData(@"CompressedChunk/compressed-chunk-0.dump", 305273)]
    [InlineData(@"CompressedChunk/compressed-chunk-1.dump", 393294)]
    public void DecompressThrows(string data, int decompressedSize)
    {
        var compressedBuffer = File.ReadAllBytes(data);

        Assert.Throws<DecoderException>(() => _decompressor.DecompressReplayData(compressedBuffer, decompressedSize));
    }
}
