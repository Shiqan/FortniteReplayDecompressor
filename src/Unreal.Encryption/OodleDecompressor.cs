using Microsoft.Extensions.DependencyInjection;
using OozSharp;
using OozSharp.Contracts;
using Unreal.Encryption.Contracts;

namespace Unreal.Encryption;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/release/Engine/Plugins/Runtime/PacketHandlers/CompressionComponents/Oodle/Source/OodleHandlerComponent/Private/OodleUtils.cpp
/// </summary>
public sealed class OodleDecompressor : IOodleDecompressor
{
    private readonly IKrakenDecompressor _kraken;

    public OodleDecompressor()
        : this(new Kraken())
    {
    }

    [ActivatorUtilitiesConstructor]
    public OodleDecompressor(IKrakenDecompressor kraken)
    {
        ArgumentNullException.ThrowIfNull(kraken);
        _kraken = kraken;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Plugins/Runtime/PacketHandlers/CompressionComponents/Oodle/Source/OodleHandlerComponent/Private/OodleUtils.cpp#L14
    /// </summary>
    /// <param name="buffer"></param>
    /// <param name="uncompressedSize"></param>
    /// <returns>Decompressed byte memory.</returns>
    public ReadOnlyMemory<byte> DecompressReplayData(ReadOnlySpan<byte> buffer, int uncompressedSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(uncompressedSize);
        return _kraken.Decompress(buffer, uncompressedSize);
    }

    /// <inheritdoc />
    public int DecompressReplayData(ReadOnlySpan<byte> buffer, Span<byte> destination) =>
        _kraken.Decompress(buffer, destination);
}
