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

    /// <summary>
    /// Decompresses <paramref name="compressedInput"/> directly into <paramref name="destination"/>.
    /// </summary>
    /// <param name="compressedInput">The compressed payload.</param>
    /// <param name="destination">The pre-allocated destination buffer matching the expected uncompressed byte count.</param>
    /// <returns>The number of decompressed bytes written to <paramref name="destination"/>.</returns>
    int Decompress(ReadOnlySpan<byte> compressedInput, Span<byte> destination)
    {
        var result = Decompress(compressedInput, destination.Length);
        result.Span.CopyTo(destination);
        return result.Length;
    }
}
