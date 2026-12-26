namespace Unreal.Encryption.Contracts;

/// <summary>
/// Decompresses Oodle-compressed Unreal replay data.
/// </summary>
public interface IOodleDecompressor
{
    /// <summary>
    /// Decompresses the specified replay buffer into <paramref name="uncompressedSize"/> bytes.
    /// </summary>
    /// <param name="buffer">The compressed buffer.</param>
    /// <param name="uncompressedSize">The expected uncompressed size in bytes.</param>
    /// <returns>The decompressed bytes.</returns>
    ReadOnlyMemory<byte> DecompressReplayData(ReadOnlySpan<byte> buffer, int uncompressedSize);

    /// <summary>
    /// Decompresses the specified replay buffer directly into <paramref name="destination"/>.
    /// </summary>
    /// <param name="buffer">The compressed buffer.</param>
    /// <param name="destination">The pre-allocated destination buffer matching the expected uncompressed size.</param>
    /// <returns>The number of decompressed bytes written to <paramref name="destination"/>.</returns>
    int DecompressReplayData(ReadOnlySpan<byte> buffer, Span<byte> destination)
    {
        var result = DecompressReplayData(buffer, destination.Length);
        result.Span.CopyTo(destination);
        return result.Length;
    }
}
