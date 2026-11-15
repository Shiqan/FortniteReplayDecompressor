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
}
