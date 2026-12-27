using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using FortniteReplayReader.Models;
using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace BenchmarkReader;

/*
 * BenchmarkDotNet Summary (.NET 11.0.1, AMD Ryzen 7 5800X, ShortRun / InProcessEmitToolchain):
 *
 * | Method                                                          | Categories                | Mean        | Ratio | Gen0    | Gen1   | Allocated | Alloc Ratio |
 * |---------------------------------------------------------------- |-------------------------- |------------:|------:|--------:|-------:|----------:|------------:|
 * | Baseline_SerializeDefaultRepMovement_UncachedBranchCheck        | DefaultRepMovementVersion | 49,800.3 ns |  1.00 |  5.7373 |      - |   96000 B |        1.00 |
 * | Optimized_SerializeDefaultRepMovement_CachedVersionQuantization | DefaultRepMovementVersion | 46,700.6 ns |  0.94 |  5.7373 |      - |   96000 B |        1.00 |
 * | Baseline_UncompactedMovementsAndResizingList                    | MovementPacking           | 35,663.4 ns |  1.00 | 21.4844 | 7.8125 |  360112 B |        1.00 |
 * | Optimized_CompactMovementsAndPackedFlags                        | MovementPacking           | 33,513.2 ns |  0.94 | 16.6016 | 5.4932 |  278192 B |        0.77 |
 * | Baseline_TwoHopPawnToPlayerLookup                               | PawnPlayerLookup          |  1,025.9 ns |  1.00 |       - |      - |         - |          NA |
 * | Optimized_DirectSinglePawnToPlayerLookup                        | PawnPlayerLookup          |    517.7 ns |  0.50 |       - |      - |         - |          NA |
 */
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class BenchmarkModelsAndBuilder
{
    private const int MovementCount = 2048;

    private readonly NetBitReader _repMovementReader;
    private readonly byte[] _repMovementBuffer = new byte[32];
    private readonly Dictionary<uint, uint> _pawnToStateChannel = new();
    private readonly Dictionary<uint, PlayerData> _players = new();
    private readonly Dictionary<uint, PlayerData> _directPawnToPlayer = new();
    private readonly uint[] _lookupKeys = new uint[256];

    private readonly FVector _loc = new(1234.5, 5678.9, 100.0) { Bits = 26, ScaleFactor = 100 };
    private readonly FVector _vel = new(100.0, -50.0, 0.0) { Bits = 10, ScaleFactor = 1 };
    private readonly FRotator _rot = new(0, 180, 0);

    public BenchmarkModelsAndBuilder()
    {
        // Minimal valid RepMovement flags + small vectors for SerializeDefaultRepMovement benchmark
        _repMovementBuffer[0] = 0b0000_0000;
        _repMovementReader = new NetBitReader(_repMovementBuffer)
        {
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_REPMOVE_SERVERFRAME_AND_HANDLE,
            NetworkReplayVersion = new NetworkReplayVersion { Changelist = 50000000u, Branch = "++Fortnite+Release-16.50" }
        };

        for (uint i = 0; i < 100; i++)
        {
            var stateChannel = i + 1000;
            var pawnChannel = i + 2000;
            var pd = new PlayerData(new FortPlayerState { PlayerId = i });
            _players[stateChannel] = pd;
            _pawnToStateChannel[pawnChannel] = stateChannel;
            _directPawnToPlayer[pawnChannel] = pd;
        }

        for (var i = 0; i < _lookupKeys.Length; i++)
        {
            _lookupKeys[i] = (uint)((i % 100) + 2000);
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("MovementPacking")]
    public int Baseline_UncompactedMovementsAndResizingList()
    {
        var list = new List<UncompactedPlayerMovement>(64);
        for (var i = 0; i < MovementCount; i++)
        {
            var rep = new UncompactedRepMovement
            {
                Location = _loc,
                LinearVelocity = _vel,
                Rotation = _rot,
                LocationQuantizationLevel = VectorQuantization.RoundTwoDecimals,
                VelocityQuantizationLevel = VectorQuantization.RoundWholeNumber,
                RotationQuantizationLevel = RotatorQuantization.ShortComponents
            };
            list.Add(new UncompactedPlayerMovement
            {
                ReplicatedMovement = rep,
                ReplicatedWorldTimeSeconds = 100f,
                bIsCrouched = false,
                bIsSprinting = true,
                bIsJumping = false
            });
        }
        return list.Count;
    }

    [Benchmark]
    [BenchmarkCategory("MovementPacking")]
    public int Optimized_CompactMovementsAndPackedFlags()
    {
        var list = new List<PlayerMovement>(64);
        for (var i = 0; i < MovementCount; i++)
        {
            var rep = new FRepMovement
            {
                Location = _loc,
                LinearVelocity = _vel,
                Rotation = _rot,
                LocationQuantizationLevel = VectorQuantization.RoundTwoDecimals,
                VelocityQuantizationLevel = VectorQuantization.RoundWholeNumber,
                RotationQuantizationLevel = RotatorQuantization.ShortComponents
            };
            list.Add(new PlayerMovement
            {
                ReplicatedMovement = rep,
                ReplicatedWorldTimeSeconds = 100f,
                bIsCrouched = false,
                bIsSprinting = true,
                bIsJumping = false
            });
        }
        return list.Count;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("PawnPlayerLookup")]
    public int Baseline_TwoHopPawnToPlayerLookup()
    {
        var sum = 0;
        for (var i = 0; i < _lookupKeys.Length; i++)
        {
            if (_pawnToStateChannel.TryGetValue(_lookupKeys[i], out var stateCh)
                && _players.TryGetValue(stateCh, out var player))
            {
                sum += player.Id ?? 0;
            }
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("PawnPlayerLookup")]
    public int Optimized_DirectSinglePawnToPlayerLookup()
    {
        var sum = 0;
        for (var i = 0; i < _lookupKeys.Length; i++)
        {
            if (_directPawnToPlayer.TryGetValue(_lookupKeys[i], out var player))
            {
                sum += player.Id ?? 0;
            }
        }
        return sum;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("DefaultRepMovementVersion")]
    public int Baseline_SerializeDefaultRepMovement_UncachedBranchCheck()
    {
        var repVer = _repMovementReader.NetworkReplayVersion;
        var sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            _repMovementReader.Seek(0);
            var q = (repVer != null && (repVer.Changelist >= 54618515u || (repVer.Branch?.Contains("+Release-41.") ?? false)))
                ? RotatorQuantization.ShortComponents
                : RotatorQuantization.ByteComponents;
            sum += (int)_repMovementReader.SerializeRepMovement(rotationQuantizationLevel: q).RotationQuantizationLevel;
        }
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("DefaultRepMovementVersion")]
    public int Optimized_SerializeDefaultRepMovement_CachedVersionQuantization()
    {
        var sum = 0;
        for (var i = 0; i < 1000; i++)
        {
            _repMovementReader.Seek(0);
            sum += (int)_repMovementReader.SerializeDefaultRepMovement().RotationQuantizationLevel;
        }
        return sum;
    }

    private readonly record struct UncompactedRepMovement
    {
        public FVector? LinearVelocity { get; init; }
        public FVector? AngularVelocity { get; init; }
        public FVector? Location { get; init; }
        public FRotator? Rotation { get; init; }
        public FVector? Acceleration { get; init; }
        public bool bSimulatedPhysicSleep { get; init; }
        public bool bRepPhysics { get; init; }
        public bool bRepAcceleration { get; init; }
        public uint ServerFrame { get; init; }
        public uint ServerPhysicsHandle { get; init; }
        public VectorQuantization LocationQuantizationLevel { get; init; }
        public VectorQuantization VelocityQuantizationLevel { get; init; }
        public RotatorQuantization RotationQuantizationLevel { get; init; }
    }

    private sealed record UncompactedPlayerMovement
    {
        public UncompactedRepMovement? ReplicatedMovement { get; init; }
        public float? ReplicatedWorldTimeSeconds { get; init; }
        public double? ReplicatedWorldTimeSecondsDouble { get; init; }
        public float? LastUpdateTime { get; init; }
        public bool? bIsCrouched { get; init; }
        public bool? bIsSprinting { get; init; }
        public bool? bIsJumping { get; init; }
        public bool? bIsSlopeSliding { get; init; }
        public bool? bIsZiplining { get; init; }
        public bool? bIsTargeting { get; init; }
        public bool? bIsDBNO { get; init; }
        public bool? bIsHonking { get; init; }
        public bool? bIsInAnyStorm { get; init; }
        public bool? bIsWaitingForEmoteInteraction { get; init; }
        public bool? bIsPlayingEmote { get; init; }
        public bool? bIsSkydiving { get; init; }
        public bool? bIsSkydivingFromLaunchPad { get; init; }
        public bool? bIsSkydivingFromBus { get; init; }
        public bool? bIsParachuteOpen { get; init; }
        public bool? bIsParachuteForcedOpen { get; init; }
        public bool? bIsInWaterVolume { get; init; }
    }
}
