using System.Security.Cryptography;
using Unreal.Encryption.Contracts;

namespace Unreal.Encryption;

/// <summary>
/// Decrypts Unreal replay payloads using AES-ECB with PKCS7 padding.
/// </summary>
public sealed class AesReplayDecryptor : IReplayDecryptor
{
    /// <inheritdoc />
    public ReadOnlyMemory<byte> Decrypt(ReadOnlySpan<byte> encryptedBytes, ReadOnlySpan<byte> key)
    {
        if (encryptedBytes.IsEmpty)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        if (key.IsEmpty)
        {
            throw new ArgumentException("Encryption key cannot be empty.", nameof(key));
        }

        using var aes = Aes.Create();
        var keyBuffer = key.ToArray();
        try
        {
            aes.Key = keyBuffer;
            return aes.DecryptEcb(encryptedBytes, PaddingMode.PKCS7);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBuffer);
        }
    }
}
