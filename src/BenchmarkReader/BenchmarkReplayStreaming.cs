using BenchmarkDotNet.Attributes;
using FortniteReplayReader;
using FortniteReplayReader.Models;
using Unreal.Core.Models.Enums;

namespace BenchmarkReader;

/*
 * BenchmarkDotNet Summary (.NET 11.0.1, AMD Ryzen 7 5800X, ShortRun / InProcessEmitToolchain):
 * chapter2season6_10.replay (17.75 MB)
 *
 * | Method                            | Mean     | StdDev   | Ratio | Gen0      | Gen1      | Gen2      | Allocated | Alloc Ratio |
 * |---------------------------------- |---------:|---------:|------:|----------:|----------:|----------:|----------:|------------:|
 * | Baseline_FullStreamLohCopy        | 225.6 ms | 13.78 ms |  1.00 | 3000.0000 | 2000.0000 |         - |  66.75 MB |        1.00 |
 * | Optimized_FullStreamPooledArchive | 235.9 ms |  2.22 ms |  1.05 | 4000.0000 | 3666.6667 | 1000.0000 |  49.82 MB |        0.75 |
 * | Optimized_ChunkedStreamSync       | 235.8 ms |  0.83 ms |  1.05 | 4000.0000 | 3666.6667 | 1000.0000 |  49.85 MB |        0.75 |
 * | Optimized_ChunkedStreamAsync      | 249.4 ms |  1.49 ms |  1.11 | 4000.0000 | 3666.6667 | 1000.0000 |  49.91 MB |        0.75 |
 * | Optimized_MinimalModeStream       | 138.5 ms |  0.23 ms |  0.62 |  500.0000 |  250.0000 |         - |     11 MB |        0.16 |
 *
 * End-to-end PerfHarness summary (chapter2season6_10.replay Full, 15 warm runs):
 *   WarmSyncFull : mean 232.93 ms (median 234.44 ms, min 193.65 ms) | 52.16 MB (vs baseline 395.10 ms | 84.54 MB)
 *   WarmAsyncFull: mean 242.16 ms (median 239.83 ms) | 52.66 MB
 *   WarmSyncMin  : mean  32.49 ms (median  30.70 ms) |  4.99 MB (season11.replay Minimal)
 */
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
public class BenchmarkReplayStreaming
{
    private readonly ReplayReader _fullReader = new(null, ParseMode.Full);
    private readonly ReplayReader _minimalReader = new(null, ParseMode.Minimal);
    private readonly string _replayPath;

    public BenchmarkReplayStreaming()
    {
        var primary = @"H:\Projects\FortniteReplayDecompressor\src\ConsoleReader\Replays\chapter2season6_10.replay";
        var relative = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"../../../../src/ConsoleReader/Replays/chapter2season6_10.replay"));
        _replayPath = File.Exists(primary) ? primary : relative;
    }

    [Benchmark(Baseline = true)]
    public int Baseline_FullStreamLohCopy()
    {
        using var stream = File.OpenRead(_replayPath);
        using var archive = new Unreal.Core.BinaryReader(stream);
        return _fullReader.ReadReplay(archive).PlayerData.Count;
    }

    [Benchmark]
    public int Optimized_FullStreamPooledArchive()
    {
        using var stream = File.OpenRead(_replayPath);
        using var archive = Unreal.Core.BinaryReader.FromStreamPooled(stream);
        return _fullReader.ReadReplay(archive).PlayerData.Count;
    }

    [Benchmark]
    public int Optimized_ChunkedStreamSync() =>
        _fullReader.ReadReplay(_replayPath).PlayerData.Count;

    [Benchmark]
    public async Task<int> Optimized_ChunkedStreamAsync() =>
        (await _fullReader.ReadReplayAsync(_replayPath)).PlayerData.Count;

    [Benchmark]
    public int Optimized_MinimalModeStream() =>
        _minimalReader.ReadReplay(_replayPath).PlayerData.Count;
}
