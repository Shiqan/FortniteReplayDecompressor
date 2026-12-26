using System.Buffers.Binary;
using Unreal.Core.Exceptions;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;
using Unreal.Core.Test.Mocks;
using Xunit;

namespace Unreal.Core.Test;

public class ReadReplayChunksTest
{
    private sealed class NonSeekableStream(byte[] data, int maxBytesPerRead = int.MaxValue) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var available = data.Length - _position;
            if (available <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(Math.Min(count, maxBytesPerRead), available);
            data.AsSpan(_position, toCopy).CopyTo(buffer.AsSpan(offset, toCopy));
            _position += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var available = data.Length - _position;
            if (available <= 0)
            {
                return ValueTask.FromResult(0);
            }

            var toCopy = Math.Min(Math.Min(buffer.Length, maxBytesPerRead), available);
            data.AsSpan(_position, toCopy).CopyTo(buffer.Span[..toCopy]);
            _position += toCopy;
            return ValueTask.FromResult(toCopy);
        }
    }

    private static byte[] BuildMinimalReplayInfo(ReplayVersionHistory version = ReplayVersionHistory.HISTORY_ENCRYPTION)
    {
        using var ms = new MemoryStream();
        using var writer = new System.IO.BinaryWriter(ms);
        writer.Write(0x1CA2E27Fu); // FileMagic
        writer.Write((uint)version);
        if (version >= ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS)
        {
            writer.Write(1); // 1 custom version entry (20 bytes)
            writer.Write(new byte[20]);
        }
        writer.Write(12345u); // LengthInMs
        writer.Write(7u);     // NetworkVersion
        writer.Write(999u);   // Changelist
        writer.Write(0);      // FriendlyName (empty FString)
        writer.Write(0u);     // IsLive = false
        if (version >= ReplayVersionHistory.HISTORY_RECORDED_TIMESTAMP)
        {
            writer.Write(DateTime.UnixEpoch.ToBinary());
        }
        if (version >= ReplayVersionHistory.HISTORY_COMPRESSION)
        {
            writer.Write(0u); // IsCompressed = false
        }
        if (version >= ReplayVersionHistory.HISTORY_ENCRYPTION)
        {
            writer.Write(0u); // IsEncrypted = false
            writer.Write(0u); // KeySize = 0
        }
        return ms.ToArray();
    }

    [Fact]
    public void ReadChunkShouldSeekEndOfChunkTest()
    {
        using var stream = new MemoryStream(new byte[] {
            0x09, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00
        });
        using var archive = new Unreal.Core.BinaryReader(stream);
        var reader = new MockReplayReader();

        reader.ReadReplayChunks(archive);
        Assert.True(archive.AtEnd());
        Assert.False(archive.IsError);
    }

    [Fact]
    public void ReplayDataChunkShouldBeSkippedTest()
    {
        using var stream = new MemoryStream(new byte[] {
            0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00
        });
        using var archive = new Unreal.Core.BinaryReader(stream);
        var reader = new MockReplayReader(parseMode: ParseMode.EventsOnly);

        reader.ReadReplayChunks(archive);
        Assert.True(archive.AtEnd());
        Assert.False(archive.IsError);
    }

    [Fact]
    public async Task ReadReplayAsync_NonSeekableStreamWithSkippedChunks_ParsesInfoAndStopsCleanlyAtEof()
    {
        var infoBytes = BuildMinimalReplayInfo(ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS);
        var chunk1 = new byte[12]; // unknown chunk type 9, size 4
        BinaryPrimitives.WriteUInt32LittleEndian(chunk1.AsSpan(0, 4), 9u);
        BinaryPrimitives.WriteInt32LittleEndian(chunk1.AsSpan(4, 4), 4);
        var chunk2 = new byte[10]; // checkpoint chunk type 2, size 2
        BinaryPrimitives.WriteUInt32LittleEndian(chunk2.AsSpan(0, 4), (uint)ReplayChunkType.Checkpoint);
        BinaryPrimitives.WriteInt32LittleEndian(chunk2.AsSpan(4, 4), 2);

        byte[] payload = [.. infoBytes, .. chunk1, .. chunk2];
        await using var stream = new NonSeekableStream(payload, maxBytesPerRead: 3);
        var reader = new MockReplayReader();

        var replay = await reader.ReadReplayAsync(stream);
        Assert.Equal(ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS, replay.Info.FileVersion);
        Assert.Equal(12345u, replay.Info.LengthInMs);
        Assert.Equal(7u, replay.Info.NetworkVersion);
        Assert.Equal(999u, replay.Info.Changelist);
    }

    [Fact]
    public async Task ReadReplayAsync_TruncatedChunkHeader_ThrowsEndOfStreamException()
    {
        var infoBytes = BuildMinimalReplayInfo();
        byte[] payload = [.. infoBytes, 0x01, 0x02, 0x03]; // only 3 bytes of 8-byte header
        await using var stream = new NonSeekableStream(payload);
        var reader = new MockReplayReader();

        await Assert.ThrowsAsync<EndOfStreamException>(() => reader.ReadReplayAsync(stream));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public async Task ReadReplayAsync_NonPositiveChunkSize_ThrowsInvalidReplayException(int invalidSize)
    {
        var infoBytes = BuildMinimalReplayInfo();
        var chunkHeader = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(chunkHeader.AsSpan(0, 4), (uint)ReplayChunkType.Checkpoint);
        BinaryPrimitives.WriteInt32LittleEndian(chunkHeader.AsSpan(4, 4), invalidSize);

        byte[] payload = [.. infoBytes, .. chunkHeader];
        await using var stream = new NonSeekableStream(payload);
        var reader = new MockReplayReader();

        await Assert.ThrowsAsync<InvalidReplayException>(() => reader.ReadReplayAsync(stream));
    }

    [Fact]
    public async Task ReadReplayAsync_TruncatedChunkBody_ThrowsEndOfStreamException()
    {
        var infoBytes = BuildMinimalReplayInfo();
        var chunkHeader = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(chunkHeader.AsSpan(0, 4), (uint)ReplayChunkType.Header);
        BinaryPrimitives.WriteInt32LittleEndian(chunkHeader.AsSpan(4, 4), 16);

        byte[] payload = [.. infoBytes, .. chunkHeader, 0xAA, 0xBB]; // only 2 of 16 bytes
        await using var stream = new NonSeekableStream(payload);
        var reader = new MockReplayReader();

        await Assert.ThrowsAsync<EndOfStreamException>(() => reader.ReadReplayAsync(stream));
    }

    [Fact]
    public async Task ReadReplayAsync_InvalidReplayInfoMagic_ThrowsInvalidReplayException()
    {
        byte[] payload = [0x01, 0x02, 0x03, 0x04];
        await using var stream = new NonSeekableStream(payload);
        var reader = new MockReplayReader();

        await Assert.ThrowsAsync<InvalidReplayException>(() => reader.ReadReplayAsync(stream));
    }

    [Fact]
    public async Task ReadReplayAsync_CancelledToken_ThrowsOperationCanceledException()
    {
        var infoBytes = BuildMinimalReplayInfo();
        await using var stream = new NonSeekableStream(infoBytes);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var reader = new MockReplayReader();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadReplayAsync(stream, cts.Token));
    }
}
