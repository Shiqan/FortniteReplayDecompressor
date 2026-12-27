using System.Buffers;
using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Unreal.Core;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace BenchmarkReader;

/*
 * BenchmarkDotNet Summary (.NET 11.0.1, AMD Ryzen 7 5800X, ShortRun / InProcessEmitToolchain):
 *
 * | Method                                              | Categories                 | Mean        | Ratio | Gen0   | Allocated | Alloc Ratio |
 * |---------------------------------------------------- |--------------------------- |------------:|------:|-------:|----------:|------------:|
 * | Baseline_ReadFString_UnbackedFallback               | FString                    | 10,239.6 ns |  1.00 | 1.7090 |   28672 B |        1.00 |
 * | Optimized_ReadFString_ZeroAllocBufferPath           | FString                    |  9,226.7 ns |  0.90 | 1.7090 |   28672 B |        1.00 |
 * | Baseline_ReadIntPacked_SpanFallback                 | IntPacked                  |  2,461.7 ns |  1.00 |      - |         - |          NA |
 * | Optimized_ReadIntPacked_ArrayFastPath               | IntPacked                  |    649.7 ns |  0.26 |      - |         - |          NA |
 * | Baseline_ReadQuantizedLwcVector_SpanFallback        | QuantizedVectorLWC         | 21,415.9 ns |  1.00 | 1.4648 |   24576 B |        1.00 |
 * | Optimized_ReadQuantizedLwcVector_TwoLoadFastPath    | QuantizedVectorLWC         |  4,173.8 ns |  0.19 | 1.4648 |   24576 B |        1.00 |
 * | Baseline_ReadQuantizedSmallVector_SpanFallback      | QuantizedVectorSmallCached | 21,172.9 ns |  1.00 | 1.4648 |   24576 B |        1.00 |
 * | Optimized_ReadQuantizedSmallVector_RegisterAndCache | QuantizedVectorSmallCached |  2,432.6 ns |  0.11 |      - |         - |        0.00 |
 * | Baseline_ReadRotationShort_AllocatingEveryRead      | RotationShort              |  4,333.7 ns |  1.00 | 0.9766 |   16384 B |        1.00 |
 * | Optimized_ReadRotationShort_CachedTable             | RotationShort              |  1,591.8 ns |  0.37 |      - |         - |        0.00 |
 * | Baseline_ReadSerializedIntNonPow2_BitLoop           | SerializedIntNonPow2       |  4,599.7 ns |  1.00 |      - |         - |          NA |
 * | Optimized_ReadSerializedIntNonPow2_BranchlessO1     | SerializedIntNonPow2       |  1,759.9 ns |  0.38 |      - |         - |          NA |
 * | Baseline_ReadSerializedInt_BitLoop                  | SerializedIntPow2          |  9,029.4 ns |  1.00 |      - |         - |          NA |
 * | Optimized_ReadSerializedInt_Pow2Mask                | SerializedIntPow2          |    647.4 ns |  0.07 |      - |         - |          NA |
 */
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class BenchmarkBitReaderFastPaths
{
    private const int BatchSize = 512;

    private readonly byte[] _pow2Data = new byte[BatchSize * 4];
    private readonly byte[] _packedData = new byte[BatchSize * 2];
    private readonly byte[] _lwcVectorData = new byte[BatchSize * 16];
    private readonly byte[] _smallVectorData = new byte[BatchSize * 8];
    private readonly byte[] _rotatorData = new byte[BatchSize * 8];
    private readonly byte[] _fstringData = new byte[BatchSize * 24];

    private readonly NetBitReader _pow2Reader;
    private readonly NetBitReader _packedArrayReader;
    private readonly NetBitReader _packedUnbackedReader;
    private readonly NetBitReader _lwcVectorArrayReader;
    private readonly NetBitReader _lwcVectorUnbackedReader;
    private readonly NetBitReader _smallVectorArrayReader;
    private readonly NetBitReader _smallVectorUnbackedReader;
    private readonly NetBitReader _rotatorReader;
    private readonly NetBitReader _fstringArrayReader;
    private readonly NetBitReader _fstringUnbackedReader;

    public BenchmarkBitReaderFastPaths()
    {
        // Populate realistic packed values: 14-bit serialized ints (MaxPacketSizeInBits = 16384)
        var rng = new Random(42);
        rng.NextBytes(_pow2Data);
        _pow2Reader = new NetBitReader(_pow2Data);

        // 1-byte packed ints (< 128 -> low bit 0)
        for (var i = 0; i < _packedData.Length; i++)
        {
            _packedData[i] = (byte)((i & 63) << 1);
        }
        _packedArrayReader = new NetBitReader(_packedData);
        _packedUnbackedReader = CreateUnbackedReader(_packedData);

        // 26-bit quantized LWC vectors (7-bit header [26 | extraInfo=1 => 0x5A] + 3*26 = 85 bits/vec)
        WriteQuantizedVectors(_lwcVectorData, componentBits: 26, BatchSize, repeating: false);
        _lwcVectorArrayReader = new NetBitReader(_lwcVectorData) { EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT };
        _lwcVectorUnbackedReader = CreateUnbackedReader(_lwcVectorData, EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT);

        // 10-bit quantized vectors (repeating velocity/acceleration pattern hitting 512-slot VectorCache)
        WriteQuantizedVectors(_smallVectorData, componentBits: 10, BatchSize, repeating: true);
        _smallVectorArrayReader = new NetBitReader(_smallVectorData) { EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT };
        _smallVectorUnbackedReader = CreateUnbackedReader(_smallVectorData, EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT);

        // Mix of (0,0,0) (25%) and (0,yaw,0) level-horizon rotators (75%)
        WriteRotators(_rotatorData, BatchSize);
        _rotatorReader = new NetBitReader(_rotatorData);

        // Valid ASCII FStrings (length + chars + null)
        WriteFStrings(_fstringData, BatchSize);
        _fstringArrayReader = new NetBitReader(_fstringData);
        _fstringUnbackedReader = CreateUnbackedReader(_fstringData);
    }

    private static NetBitReader CreateUnbackedReader(byte[] data, EngineNetworkVersionHistory engineVersion = default)
    {
        var reader = new NetBitReader { EngineNetworkVersion = engineVersion };
        reader.FillBuffer(new NonArrayMemoryManager(data).Memory);
        return reader;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("SerializedIntPow2")]
    public uint Baseline_ReadSerializedInt_BitLoop()
    {
        _pow2Reader.Seek(0);
        uint sum = 0;
        const int maxValue = 1 << 14;
        for (var i = 0; i < BatchSize; i++)
        {
            uint value = 0;
            for (uint mask = 1; (value + mask) < maxValue; mask <<= 1)
            {
                if (_pow2Reader.ReadBit())
                {
                    value |= mask;
                }
            }
            sum += value;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("SerializedIntPow2")]
    public uint Optimized_ReadSerializedInt_Pow2Mask()
    {
        _pow2Reader.Seek(0);
        uint sum = 0;
        const int maxValue = 1 << 14;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _pow2Reader.ReadSerializedInt(maxValue);
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("SerializedIntNonPow2")]
    public uint Baseline_ReadSerializedIntNonPow2_BitLoop()
    {
        _pow2Reader.Seek(0);
        uint sum = 0;
        const int maxValue = 45;
        for (var i = 0; i < BatchSize; i++)
        {
            uint value = 0;
            for (uint mask = 1; (value + mask) < maxValue; mask <<= 1)
            {
                if (_pow2Reader.ReadBit())
                {
                    value |= mask;
                }
            }
            sum += value;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("SerializedIntNonPow2")]
    public uint Optimized_ReadSerializedIntNonPow2_BranchlessO1()
    {
        _pow2Reader.Seek(0);
        uint sum = 0;
        const int maxValue = 45;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _pow2Reader.ReadSerializedInt(maxValue);
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("IntPacked")]
    public uint Baseline_ReadIntPacked_SpanFallback()
    {
        _packedUnbackedReader.Seek(0);
        uint sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _packedUnbackedReader.ReadIntPacked();
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("IntPacked")]
    public uint Optimized_ReadIntPacked_ArrayFastPath()
    {
        _packedArrayReader.Seek(0);
        uint sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _packedArrayReader.ReadIntPacked();
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("QuantizedVectorLWC")]
    public double Baseline_ReadQuantizedLwcVector_SpanFallback()
    {
        _lwcVectorUnbackedReader.Seek(0);
        double sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _lwcVectorUnbackedReader.ReadPackedVector(100, 30).X;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("QuantizedVectorLWC")]
    public double Optimized_ReadQuantizedLwcVector_TwoLoadFastPath()
    {
        _lwcVectorArrayReader.Seek(0);
        double sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _lwcVectorArrayReader.ReadPackedVector(100, 30).X;
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("QuantizedVectorSmallCached")]
    public double Baseline_ReadQuantizedSmallVector_SpanFallback()
    {
        _smallVectorUnbackedReader.Seek(0);
        double sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _smallVectorUnbackedReader.ReadPackedVector(1, 24).X;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("QuantizedVectorSmallCached")]
    public double Optimized_ReadQuantizedSmallVector_RegisterAndCache()
    {
        _smallVectorArrayReader.Seek(0);
        double sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _smallVectorArrayReader.ReadPackedVector(1, 24).X;
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("RotationShort")]
    public float Baseline_ReadRotationShort_AllocatingEveryRead()
    {
        _rotatorReader.Seek(0);
        float sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            var pitch = _rotatorReader.ReadBit() ? _rotatorReader.ReadUInt16() * 360 / 65536 : 0;
            var yaw = _rotatorReader.ReadBit() ? _rotatorReader.ReadUInt16() * 360 / 65536 : 0;
            var roll = _rotatorReader.ReadBit() ? _rotatorReader.ReadUInt16() * 360 / 65536 : 0;
            var rot = new FRotator(pitch, yaw, roll);
            sum += rot.Yaw;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("RotationShort")]
    public float Optimized_ReadRotationShort_CachedTable()
    {
        _rotatorReader.Seek(0);
        float sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _rotatorReader.ReadRotationShort().Yaw;
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("FString")]
    public int Baseline_ReadFString_UnbackedFallback()
    {
        _fstringUnbackedReader.Seek(0);
        var sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _fstringUnbackedReader.ReadFString().Length;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("FString")]
    public int Optimized_ReadFString_ZeroAllocBufferPath()
    {
        _fstringArrayReader.Seek(0);
        var sum = 0;
        for (var i = 0; i < BatchSize; i++)
        {
            sum += _fstringArrayReader.ReadFString().Length;
        }
        return sum;
    }

    private static void WriteQuantizedVectors(byte[] buffer, int componentBits, int count, bool repeating)
    {
        var bitPos = 0;
        for (var i = 0; i < count; i++)
        {
            WriteBits(buffer, ref bitPos, (ulong)((componentBits & 63) | 64), 7);
            var v = repeating ? (ulong)(i & 15) : (ulong)(i + 1);
            WriteBits(buffer, ref bitPos, v, componentBits);
            WriteBits(buffer, ref bitPos, v + 1, componentBits);
            WriteBits(buffer, ref bitPos, 0UL, componentBits);
        }
    }

    private static void WriteRotators(byte[] buffer, int count)
    {
        var bitPos = 0;
        for (var i = 0; i < count; i++)
        {
            if ((i & 3) == 0)
            {
                // (0, 0, 0)
                WriteBits(buffer, ref bitPos, 0UL, 3);
            }
            else
            {
                // (0, yaw, 0) -> pitch=0 (1 bit), yawPresent=1 (1 bit), yaw16 (16 bits), roll=0 (1 bit)
                WriteBits(buffer, ref bitPos, 0UL, 1);
                WriteBits(buffer, ref bitPos, 1UL, 1);
                WriteBits(buffer, ref bitPos, (ulong)((i * 182) & 0xFFFF), 16);
                WriteBits(buffer, ref bitPos, 0UL, 1);
            }
        }
    }

    private static void WriteFStrings(byte[] buffer, int count)
    {
        var pos = 0;
        ReadOnlySpan<byte> text = "PlayerPawn_Athena"u8;
        for (var i = 0; i < count; i++)
        {
            var len = text.Length + 1;
            BitConverter.TryWriteBytes(buffer.AsSpan(pos, 4), len);
            pos += 4;
            text.CopyTo(buffer.AsSpan(pos));
            pos += text.Length;
            buffer[pos++] = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteBits(byte[] buffer, ref int bitPos, ulong value, int bitCount)
    {
        for (var i = 0; i < bitCount; i++)
        {
            if (((value >> i) & 1UL) != 0)
            {
                buffer[bitPos >> 3] |= (byte)(1 << (bitPos & 7));
            }
            bitPos++;
        }
    }

    private sealed class NonArrayMemoryManager(byte[] array) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => array.AsSpan();
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }
}
