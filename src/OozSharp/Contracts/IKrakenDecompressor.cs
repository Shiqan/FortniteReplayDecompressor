namespace OozSharp.Contracts;

/// <summary>
/// Decompresses Oodle Kraken / Mermaid compressed payloads.
/// </summary>
public interface IKrakenDecompressor
{
    /// <summary>
    /// Decompresses <paramref name="compressedInput"/> into a buffer of <paramref name="uncompressedSize"/> bytes.
    /// </summary>
    /// <param name="compressedInput">The compressed payload.</param>
    /// <param name="uncompressedSize">The expected uncompressed byte count.</param>
    /// <returns>The decompressed payload.</returns>
    ReadOnlyMemory<byte> Decompress(ReadOnlySpan<byte> compressedInput, int uncompressedSize);
}
