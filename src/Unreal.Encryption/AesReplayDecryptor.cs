using System.Security.Cryptography;
using Unreal.Encryption.Contracts;

namespace Unreal.Encryption;

/// <summary>
/// Decrypts Unreal replay payloads using AES-ECB with PKCS7 padding.
/// </summary>
public sealed class AesReplayDecryptor : IReplayDecryptor
{
    [ThreadStatic]
    private static CachedAesState? s_cachedAes;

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

        var aes = GetAesWithKey(key);
        return aes.DecryptEcb(encryptedBytes, PaddingMode.PKCS7);
    }

    /// <inheritdoc />
    public int Decrypt(ReadOnlySpan<byte> encryptedBytes, ReadOnlySpan<byte> key, Span<byte> destination)
    {
        if (encryptedBytes.IsEmpty)
        {
            return 0;
        }

        if (key.IsEmpty)
        {
            throw new ArgumentException("Encryption key cannot be empty.", nameof(key));
        }

        var aes = GetAesWithKey(key);
        if (!aes.TryDecryptEcb(encryptedBytes, destination, PaddingMode.PKCS7, out var bytesWritten))
        {
            throw new ArgumentException("Destination buffer is too small for decrypted payload.", nameof(destination));
        }

        return bytesWritten;
    }

    private static Aes GetAesWithKey(ReadOnlySpan<byte> key)
    {
        var cached = s_cachedAes ??= new CachedAesState();
        return cached.GetOrUpdateAes(key);
    }

    private sealed class CachedAesState
    {
        private readonly Aes _aes = Aes.Create();
        private byte[]? _keyBytes;

        public Aes GetOrUpdateAes(ReadOnlySpan<byte> key)
        {
            if (_keyBytes is not null && _keyBytes.AsSpan().SequenceEqual(key))
            {
                return _aes;
            }

            if (_keyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(_keyBytes);
            }

            var copy = key.ToArray();
            _aes.Key = copy;
            _keyBytes = copy;
            return _aes;
        }
    }
}
