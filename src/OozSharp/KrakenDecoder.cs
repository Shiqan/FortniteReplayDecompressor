using System.Buffers;

namespace OozSharp;

internal sealed class KrakenDecoder : IDisposable
{
    private const int DefaultScratchSize = 0x6C000;
    private bool _disposed;

    internal int SourceUsed { get; set; }
    internal int DestinationUsed { get; set; }
    internal KrakenHeader? Header { get; set; }
    internal int ScratchSize { get; } = DefaultScratchSize;
    internal byte[] Scratch { get; }

    public KrakenDecoder()
    {
        Scratch = ArrayPool<byte>.Shared.Rent(ScratchSize);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ArrayPool<byte>.Shared.Return(Scratch);
    }
}
