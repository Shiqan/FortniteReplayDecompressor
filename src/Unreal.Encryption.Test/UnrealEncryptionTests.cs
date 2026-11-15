using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using OozSharp.Contracts;
using Unreal.Encryption.Contracts;
using Xunit;

namespace Unreal.Encryption.Test;

public sealed class UnrealEncryptionTests
{
    [Fact]
    public void AddUnrealEncryptionRegistersServices()
    {
        var services = new ServiceCollection();
        services.AddUnrealEncryption();

        using var provider = services.BuildServiceProvider();

        var kraken = provider.GetRequiredService<IKrakenDecompressor>();
        var oodle = provider.GetRequiredService<IOodleDecompressor>();
        var decryptor = provider.GetRequiredService<IReplayDecryptor>();

        Assert.NotNull(kraken);
        Assert.IsType<OodleDecompressor>(oodle);
        Assert.IsType<AesReplayDecryptor>(decryptor);
    }

    [Fact]
    public void AesReplayDecryptorDecryptsAesEcbPayload()
    {
        var decryptor = new AesReplayDecryptor();
        var key = new byte[16];
        RandomNumberGenerator.Fill(key);
        var expected = Encoding.UTF8.GetBytes("Fortnite replay encrypted payload!");

        byte[] encrypted;
        using (var aes = Aes.Create())
        {
            aes.Key = key;
            encrypted = aes.EncryptEcb(expected, PaddingMode.PKCS7);
        }

        var actual = decryptor.Decrypt(encrypted, key);

        Assert.Equal(expected, actual.ToArray());
    }

    [Fact]
    public void AesReplayDecryptorReturnsEmptyForEmptyInput()
    {
        var decryptor = new AesReplayDecryptor();
        var result = decryptor.Decrypt(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);
        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void AesReplayDecryptorThrowsWhenKeyIsEmpty()
    {
        var decryptor = new AesReplayDecryptor();
        Assert.Throws<ArgumentException>(() => decryptor.Decrypt(new byte[] { 1, 2, 3, 4 }, ReadOnlySpan<byte>.Empty));
    }
}
