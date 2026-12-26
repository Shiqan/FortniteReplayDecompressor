namespace Unreal.Encryption.Contracts;

/// <summary>
/// Decrypts encrypted Unreal replay buffers.
/// </summary>
public interface IReplayDecryptor
{
    /// <summary>
    /// Decrypts <paramref name="encryptedBytes"/> using the provided <paramref name="key"/>.
    /// </summary>
    /// <param name="encryptedBytes">The encrypted payload.</param>
    /// <param name="key">The decryption key bytes.</param>
    /// <returns>The decrypted payload.</returns>
    ReadOnlyMemory<byte> Decrypt(ReadOnlySpan<byte> encryptedBytes, ReadOnlySpan<byte> key);

    /// <summary>
    /// Decrypts <paramref name="encryptedBytes"/> using <paramref name="key"/> directly into <paramref name="destination"/>.
    /// </summary>
    /// <param name="encryptedBytes">The encrypted payload.</param>
    /// <param name="key">The decryption key bytes.</param>
    /// <param name="destination">The pre-allocated destination buffer (at least <paramref name="encryptedBytes"/>.Length bytes).</param>
    /// <returns>The number of decrypted bytes written to <paramref name="destination"/>.</returns>
    int Decrypt(ReadOnlySpan<byte> encryptedBytes, ReadOnlySpan<byte> key, Span<byte> destination)
    {
        var result = Decrypt(encryptedBytes, key);
        result.Span.CopyTo(destination);
        return result.Length;
    }
}
