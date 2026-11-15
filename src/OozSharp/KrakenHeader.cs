using OozSharp.Exceptions;

namespace OozSharp;

internal sealed unsafe class KrakenHeader
{
    public DecoderTypes DecoderType { get; init; }
    public bool RestartDecoder { get; init; }
    public bool Uncompressed { get; init; }
    public bool UseChecksums { get; init; }

    public KrakenHeader(byte* source)
    {
        var firstByte = source[0];
        var secondByte = source[1];

        if ((firstByte & 0xF) == 0xC)
        {
            if (((firstByte >> 4) & 3) != 0)
            {
                throw new DecoderException($"Failed to decode header. ((source[0] >> 4) & 3) != 0");
            }

            RestartDecoder = ((firstByte >> 7) & 0x1) == 0x01;
            Uncompressed = ((firstByte >> 6) & 0x1) == 0x01;

            DecoderType = (DecoderTypes)(secondByte & 0x7F);
            UseChecksums = ((secondByte >> 7) & 0x1) == 0x01;
        }
        else
        {
            throw new DecoderException($"Failed to decode header. (source[0] & 0xF) != 0xC");
        }
    }
}
