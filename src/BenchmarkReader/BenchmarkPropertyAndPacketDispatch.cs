using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace BenchmarkReader;

/*
 * BenchmarkDotNet Summary (.NET 11.0.1, AMD Ryzen 7 5800X, ShortRun / InProcessEmitToolchain):
 *
 * | Method                                                | Categories                | Mean         | Ratio | Gen0   | Allocated | Alloc Ratio |
 * |------------------------------------------------------ |-------------------------- |-------------:|------:|-------:|----------:|------------:|
 * | Baseline_NetFieldParser_ColdGroupAndExportsEachCall   | NetFieldParserCache       | 33,297.43 ns |  1.00 | 7.8735 |  132000 B |        1.00 |
 * | Optimized_NetFieldParser_CachedMetadataAndResetAction | NetFieldParserCache       |  9,479.09 ns |  0.28 |      - |         - |        0.00 |
 * | Baseline_PartialBunch_NewByteArrayAppendData          | PartialBunch              |    147.34 ns |  1.00 | 0.1965 |    3288 B |        1.00 |
 * | Optimized_PartialBunch_ReusableBuffer                 | PartialBunch              |     38.22 ns |  0.26 |      - |         - |        0.00 |
 * | Baseline_ReceiveProperties_CmdReaderCopyFallback      | ReceivePropertiesPipeline | 32,087.46 ns |  1.00 | 1.6479 |   28000 B |        1.00 |
 * | Optimized_ReceiveProperties_DirectInPlaceCore         | ReceivePropertiesPipeline | 30,494.09 ns |  0.95 | 1.6479 |   28000 B |        1.00 |
 * | Baseline_CmdReaderFillBitsFrom_CopyPerProperty        | ScopedProperty            |  4,936.62 ns |  1.00 |      - |         - |          NA |
 * | Optimized_ScopedSetTempEnd_ZeroCopy                   | ScopedProperty            |  1,917.71 ns |  0.39 |      - |         - |          NA |
 */
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class BenchmarkPropertyAndPacketDispatch
{
    private const int IterationCount = 500;

    private readonly byte[] _propStream;
    private readonly byte[] _partialChunk = new byte[512];
    private readonly NetBitReader _sourceReader;
    private readonly NetBitReader _cmdReader = new();
    private readonly byte[] _reusablePartialBuffer = new byte[2048];
    private readonly NetBitReader _reusablePartialReader = new();

    private readonly NetFieldTypeRegistry _registry;
    private readonly NetFieldParser _parser;
    private readonly NetFieldExportGroup _warmGroup;
    private readonly byte[] _repMovementBits;
    private readonly NetBitReader _repMovementReader;
    private readonly byte[] _propPayloadBytes;
    private readonly NetBitReader _propPayloadReader;
    private readonly NonNetBitReader _wrappedPropPayloadReader;

    private readonly OptimizedDirectReader _directPipelineReader;
    private readonly VirtualFallbackReader _virtualFallbackReader;

    public BenchmarkPropertyAndPacketDispatch()
    {
        _propStream = new byte[IterationCount * 8];
        Random.Shared.NextBytes(_propStream);
        Random.Shared.NextBytes(_partialChunk);
        _sourceReader = new NetBitReader(_propStream);

        var options = new NetFieldRegistryOptions();
        options.AddType<FortPlayerState>();
        options.AddType<PlayerPawn>();
        _registry = new NetFieldTypeRegistry(options.RegisteredTypes, ParseMode.Full, null);
        var guidCache = new NetGuidCache();
        _parser = new NetFieldParser(guidCache, _registry);

        _warmGroup = new NetFieldExportGroup
        {
            PathName = "/Script/FortniteGame.FortPlayerStateAthena",
            NetFieldExportsLength = 2,
            NetFieldExports =
            [
                new NetFieldExport { Handle = 0, Name = "KillScore", Type = "PropertyInt" },
                new NetFieldExport { Handle = 1, Name = "Place", Type = "PropertyInt" }
            ]
        };

        _repMovementBits = new byte[8];
        BitConverter.TryWriteBytes(_repMovementBits.AsSpan(0, 4), 12);
        BitConverter.TryWriteBytes(_repMovementBits.AsSpan(4, 4), 3);
        _repMovementReader = new NetBitReader(_repMovementBits);

        // Packed stream for ReceiveProperties: handle=1 (0x02), numBits=32 (0x40), value=12, terminator handle=0 (0x00)
        _propPayloadBytes = new byte[8];
        _propPayloadBytes[0] = 0x02;
        _propPayloadBytes[1] = 0x40;
        BitConverter.TryWriteBytes(_propPayloadBytes.AsSpan(2, 4), 12);
        _propPayloadBytes[6] = 0x00;
        _propPayloadReader = new NetBitReader(_propPayloadBytes);
        _wrappedPropPayloadReader = new NonNetBitReader(_propPayloadBytes);

        _directPipelineReader = new OptimizedDirectReader(_registry);
        _virtualFallbackReader = new VirtualFallbackReader(_registry);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("ScopedProperty")]
    public int Baseline_CmdReaderFillBitsFrom_CopyPerProperty()
    {
        _sourceReader.Seek(0);
        var sum = 0;
        for (var i = 0; i < IterationCount; i++)
        {
            _cmdReader.FillBitsFrom(_sourceReader, 32);
            sum += _cmdReader.ReadInt32();
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("ScopedProperty")]
    public int Optimized_ScopedSetTempEnd_ZeroCopy()
    {
        _sourceReader.Seek(0);
        var sum = 0;
        for (var i = 0; i < IterationCount; i++)
        {
            _sourceReader.SetTempEnd(32, FBitArchiveEndIndex.RECEIVE_PROPERTIES);
            sum += _sourceReader.ReadInt32();
            _sourceReader.RestoreTempEnd(FBitArchiveEndIndex.RECEIVE_PROPERTIES);
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("PartialBunch")]
    public int Baseline_PartialBunch_NewByteArrayAppendData()
    {
        var partial = new NetBitReader(_partialChunk, 512 * 8);
        partial.AppendDataFromChecked(_partialChunk, 512 * 8);
        partial.AppendDataFromChecked(_partialChunk, 512 * 8);
        return partial.LastBit;
    }

    [Benchmark]
    [BenchmarkCategory("PartialBunch")]
    public int Optimized_PartialBunch_ReusableBuffer()
    {
        const int chunkBytes = 512;
        const int chunkBits = chunkBytes * 8;
        _partialChunk.AsSpan().CopyTo(_reusablePartialBuffer);
        _partialChunk.AsSpan().CopyTo(_reusablePartialBuffer.AsSpan(chunkBytes));
        _partialChunk.AsSpan().CopyTo(_reusablePartialBuffer.AsSpan(chunkBytes * 2));
        _reusablePartialReader.FillBuffer(_reusablePartialBuffer.AsSpan(0, chunkBytes * 3), chunkBits * 3);
        return _reusablePartialReader.LastBit;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("NetFieldParserCache")]
    public int Baseline_NetFieldParser_ColdGroupAndExportsEachCall()
    {
        var sum = 0;
        for (var i = 0; i < IterationCount; i++)
        {
            // Fresh uncached NetFieldExportGroup + NetFieldExport (pre-caching path cost)
            var group = new NetFieldExportGroup
            {
                PathName = _warmGroup.PathName,
                NetFieldExportsLength = 2,
                NetFieldExports =
                [
                    new NetFieldExport { Handle = 0, Name = "KillScore", Type = "PropertyInt" },
                    new NetFieldExport { Handle = 1, Name = "Place", Type = "PropertyInt" }
                ]
            };
            var instance = _parser.CreateType(group)!;
            _repMovementReader.Seek(0);
            _repMovementReader.SetTempEnd(32, FBitArchiveEndIndex.RECEIVE_PROPERTIES);
            _parser.ReadField(instance, group.NetFieldExports[0]!, 0, group, _repMovementReader);
            _repMovementReader.RestoreTempEnd(FBitArchiveEndIndex.RECEIVE_PROPERTIES);
            sum += (int)(((FortPlayerState)instance).KillScore ?? 0);
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("NetFieldParserCache")]
    public int Optimized_NetFieldParser_CachedMetadataAndResetAction()
    {
        var sum = 0;
        for (var i = 0; i < IterationCount; i++)
        {
            var instance = _parser.CreateType(_warmGroup)!;
            _repMovementReader.Seek(0);
            _repMovementReader.SetTempEnd(32, FBitArchiveEndIndex.RECEIVE_PROPERTIES);
            _parser.ReadField(instance, _warmGroup.NetFieldExports[0]!, 0, _warmGroup, _repMovementReader);
            _repMovementReader.RestoreTempEnd(FBitArchiveEndIndex.RECEIVE_PROPERTIES);
            sum += (int)(((FortPlayerState)instance).KillScore ?? 0);
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("ReceivePropertiesPipeline")]
    public int Baseline_ReceiveProperties_CmdReaderCopyFallback()
    {
        _virtualFallbackReader.ResetCounter();
        for (var i = 0; i < IterationCount; i++)
        {
            _wrappedPropPayloadReader.Seek(0);
            _virtualFallbackReader.RunReceiveProperties(_wrappedPropPayloadReader, _warmGroup, channelIndex: 0);
        }
        return _virtualFallbackReader.CallCount;
    }

    [Benchmark]
    [BenchmarkCategory("ReceivePropertiesPipeline")]
    public int Optimized_ReceiveProperties_DirectInPlaceCore()
    {
        _directPipelineReader.ResetCounter();
        for (var i = 0; i < IterationCount; i++)
        {
            _propPayloadReader.Seek(0);
            _directPipelineReader.RunReceiveProperties(_propPayloadReader, _warmGroup, channelIndex: 0);
        }
        return _directPipelineReader.CallCount;
    }

    private sealed class NonNetBitReader(byte[] data) : BitReader(data);

    private class BaseSyntheticReader : ReplayReader<Replay>
    {
        public int CallCount { get; private set; }

        public BaseSyntheticReader(INetFieldTypeRegistry registry)
            : base(null, registry, Microsoft.Extensions.Options.Options.Create(new ReplayReaderOptions { ParseMode = ParseMode.Full }))
        {
            Channels[0] = new UChannel { ChannelIndex = 0 };
        }

        public void ResetCounter() => CallCount = 0;

        public void RunReceiveProperties(FBitArchive archive, NetFieldExportGroup group, uint channelIndex)
            => ReceiveProperties(archive, group, channelIndex, out _, DefaultSession, enablePropertyChecksum: false);

        protected override void OnExportRead(uint channelIndex, INetFieldExportGroup? exportGroup) => CallCount++;
        protected override void OnExternalDataRead(uint channelIndex, IExternalData? exportGroup) { }
        protected override void OnNetDeltaRead(uint channelIndex, NetDeltaUpdate update) { }
    }

    private sealed class OptimizedDirectReader(INetFieldTypeRegistry registry) : BaseSyntheticReader(registry);

    private sealed class VirtualFallbackReader(INetFieldTypeRegistry registry) : BaseSyntheticReader(registry)
    {
        protected override void ReceivedPacket(FBitArchive bitReader, ReplayParseSession session) =>
            base.ReceivedPacket(bitReader, session);
    }
}
