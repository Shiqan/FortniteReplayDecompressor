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
}
