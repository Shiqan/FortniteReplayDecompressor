using FortniteReplayReader.Contracts;
using FortniteReplayReader.Models;
using FortniteReplayReader.Models.NetFieldExports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Unreal.Core;
using Unreal.Core.Contracts;
using Unreal.Core.Models.Enums;
using Unreal.Encryption.Contracts;
using Xunit;

namespace FortniteReplayReader.Test;

public class FortniteReplayReaderServiceCollectionExtensionsTest
{
    private static string? FindSampleReplayPath(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "ConsoleReader", "Replays", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    [Fact]
    public void AddFortniteReplayReader_ResolvesAllContractsAndOptions()
    {
        var services = new ServiceCollection();
        services
            .AddFortniteReplayReader(options => options.ParseMode = ParseMode.Normal)
            .IgnoreExportGroup<HealthSet>();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var reader1 = provider.GetRequiredService<IFortniteReplayReader>();
        var reader2 = provider.GetRequiredService<IReplayReader<FortniteReplay>>();
        var concreteReader = provider.GetRequiredService<ReplayReader>();
        var builder = provider.GetRequiredService<IFortniteReplayBuilder>();
        var oodle = provider.GetRequiredService<IOodleDecompressor>();
        var decryptor = provider.GetRequiredService<IReplayDecryptor>();
        var registry = provider.GetRequiredService<INetFieldTypeRegistry>();
        var options = provider.GetRequiredService<IOptions<ReplayReaderOptions>>();

        Assert.NotNull(reader1);
        Assert.NotNull(reader2);
        Assert.Same(reader1, reader2);
        Assert.Same(reader1, concreteReader);
        Assert.NotNull(builder);
        Assert.NotNull(oodle);
        Assert.NotNull(decryptor);
        Assert.Equal(ParseMode.Normal, options.Value.ParseMode);
        Assert.Contains(typeof(HealthSet), registry.IgnoredTypes);
        Assert.False(registry.WillReadType("/Script/FortniteGame.FortRegenHealthSet"));
        Assert.True(registry.WillReadType("/Game/Athena/Athena_GameState.Athena_GameState_C"));
    }

    [Fact]
    public async Task ReadReplayAsync_ConcurrentCallsOnSingleSharedSingleton_MatchSequentialBaselines()
    {
        string[] replayFiles = ["season11.replay", "season11.31.replay", "season12.replay"];
        var replayPaths = replayFiles.Select(FindSampleReplayPath).ToArray();
        Assert.All(replayPaths, Assert.NotNull);

        var services = new ServiceCollection();
        services.AddFortniteReplayReader(options => options.ParseMode = ParseMode.Minimal);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var sharedReader = provider.GetRequiredService<IFortniteReplayReader>();
        var concreteReader = provider.GetRequiredService<ReplayReader>();

        // Capture isolated sequential baselines first.
        var baselines = new FortniteReplay[replayPaths.Length];
        for (var i = 0; i < replayPaths.Length; i++)
        {
            var isolatedReader = new ReplayReader(logger: null, parseMode: ParseMode.Minimal);
            baselines[i] = isolatedReader.ReadReplay(replayPaths[i]!);
            Assert.NotNull(baselines[i].GameData.GameSessionId);
            Assert.NotEmpty(baselines[i].PlayerData);
            Assert.NotEmpty(baselines[i].Eliminations);
        }

        // Launch multiple concurrent parses of distinct replays against the single shared singleton instance.
        const int copiesPerReplay = 2;
        var tasks = new List<(int ReplayIndex, Task<FortniteReplay> Task)>(replayPaths.Length * copiesPerReplay);
        for (var copy = 0; copy < copiesPerReplay; copy++)
        {
            for (var i = 0; i < replayPaths.Length; i++)
            {
                var path = replayPaths[i]!;
                tasks.Add((i, Task.Run(() => sharedReader.ReadReplayAsync(path))));
            }
        }

        await Task.WhenAll(tasks.Select(t => t.Task));

        // Shared reader's default/test properties must remain untouched after concurrent parses.
        Assert.Null(concreteReader.Branch);
        Assert.Equal(0, concreteReader.Major);
        Assert.Equal(0, concreteReader.Minor);

        foreach (var (replayIndex, task) in tasks)
        {
            var expected = baselines[replayIndex];
            var actual = await task;

            Assert.Equal(expected.GameData.GameSessionId, actual.GameData.GameSessionId);
            Assert.Equal(expected.Header.Major, actual.Header.Major);
            Assert.Equal(expected.Header.Minor, actual.Header.Minor);
            Assert.Equal(expected.Header.Branch, actual.Header.Branch);

            var expectedPlayers = expected.PlayerData
                .OrderBy(p => p.Id)
                .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => (p.Id, p.PlayerId, p.PlayerName, p.TeamIndex, p.Placement, p.Kills, p.TeamKills, p.IsBot, p.IsReplayOwner))
                .ToArray();
            var actualPlayers = actual.PlayerData
                .OrderBy(p => p.Id)
                .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => (p.Id, p.PlayerId, p.PlayerName, p.TeamIndex, p.Placement, p.Kills, p.TeamKills, p.IsBot, p.IsReplayOwner))
                .ToArray();
            Assert.Equal(expectedPlayers, actualPlayers);

            var expectedTeams = expected.TeamData
                .OrderBy(t => t.TeamIndex)
                .Select(t => (t.TeamIndex, t.Placement, t.TeamKills, t.PartyOwnerId, PlayerIds: string.Join(",", t.PlayerIds)))
                .ToArray();
            var actualTeams = actual.TeamData
                .OrderBy(t => t.TeamIndex)
                .Select(t => (t.TeamIndex, t.Placement, t.TeamKills, t.PartyOwnerId, PlayerIds: string.Join(",", t.PlayerIds)))
                .ToArray();
            Assert.Equal(expectedTeams, actualTeams);

            Assert.Equal(expected.Eliminations, actual.Eliminations);

            var expectedKillFeed = expected.KillFeed
                .Select(k => (k.PlayerId, k.PlayerName, k.FinisherOrDowner, k.DeathCause, k.IsDowned, k.IsRevived, k.Distance))
                .ToArray();
            var actualKillFeed = actual.KillFeed
                .Select(k => (k.PlayerId, k.PlayerName, k.FinisherOrDowner, k.DeathCause, k.IsDowned, k.IsRevived, k.Distance))
                .ToArray();
            Assert.Equal(expectedKillFeed, actualKillFeed);
        }
    }

    [Fact]
    public async Task ReadReplay_AndReadReplayAsync_ViaDependencyInjection_ProduceConsistentResultsAndResetState()
    {
        var replayPath = FindSampleReplayPath("season11.replay");
        Assert.NotNull(replayPath);

        var services = new ServiceCollection();
        services.AddFortniteReplayReader(options => options.ParseMode = ParseMode.Minimal);

        using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IFortniteReplayReader>();

        var syncReplay = reader.ReadReplay(replayPath!);
        var expectedPlayers = syncReplay.PlayerData.Count;
        var expectedTeams = syncReplay.TeamData.Count;
        var expectedKillFeed = syncReplay.KillFeed.Count;
        var expectedEliminations = syncReplay.Eliminations.Count;

        var asyncReplay = await reader.ReadReplayAsync(replayPath!);
        var bytesReplay = reader.ReadReplay(await File.ReadAllBytesAsync(replayPath!));

        // Earlier replay instances must retain snapshotted collections after reusing the same reader.
        Assert.Equal(expectedPlayers, syncReplay.PlayerData.Count);
        Assert.Equal(expectedTeams, syncReplay.TeamData.Count);
        Assert.Equal(expectedKillFeed, syncReplay.KillFeed.Count);
        Assert.Equal(expectedEliminations, syncReplay.Eliminations.Count);

        Assert.NotEmpty(syncReplay.PlayerData);
        Assert.NotEmpty(syncReplay.Eliminations);
        Assert.NotNull(syncReplay.GameData.GameSessionId);

        // Reusing the same reader instance must reset builder/reader state cleanly across replays.
        Assert.Equal(syncReplay.PlayerData.Count, asyncReplay.PlayerData.Count);
        Assert.Equal(syncReplay.Eliminations.Count, asyncReplay.Eliminations.Count);
        Assert.Equal(syncReplay.KillFeed.Count, asyncReplay.KillFeed.Count);
        Assert.Equal(syncReplay.GameData.GameSessionId, asyncReplay.GameData.GameSessionId);

        Assert.Equal(syncReplay.PlayerData.Count, bytesReplay.PlayerData.Count);
        Assert.Equal(syncReplay.Eliminations.Count, bytesReplay.Eliminations.Count);
    }

    [Fact]
    public async Task ReadReplay_ValidatesArgumentsAndCancellationCleanly()
    {
        var services = new ServiceCollection();
        services.AddFortniteReplayReader();

        using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IFortniteReplayReader>();

        Assert.Throws<ArgumentNullException>(() => reader.ReadReplay((string)null!));
        Assert.Throws<ArgumentException>(() => reader.ReadReplay(" "));
        Assert.Throws<ArgumentNullException>(() => reader.ReadReplay((Stream)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => reader.ReadReplayAsync((string)null!));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadReplayAsync(" "));
        await Assert.ThrowsAsync<ArgumentNullException>(() => reader.ReadReplayAsync((Stream)null!));

        using var cancelledCts = new CancellationTokenSource();
        await cancelledCts.CancelAsync();
        using var ms = new MemoryStream([1, 2, 3]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadReplayAsync(ms, cancelledCts.Token));
    }

    [Fact]
    public async Task ReadReplayAsync_NonSeekableStreamingSubclass_MatchesSyncReadReplayAcrossSampleReplays()
    {
        string[] replayFiles = ["season11.replay", "season11.31.replay", "season12.replay"];
        var replayPaths = replayFiles.Select(FindSampleReplayPath).ToArray();
        Assert.All(replayPaths, Assert.NotNull);

        var services = new ServiceCollection();
        services.AddFortniteReplayReader(options => options.ParseMode = ParseMode.Minimal);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var sharedReader = provider.GetRequiredService<IFortniteReplayReader>();

        var baselines = replayPaths
            .Select(path => new ReplayReader(logger: null, parseMode: ParseMode.Minimal).ReadReplay(path!))
            .ToArray();

        var tasks = replayPaths
            .Select((path, index) => (index, task: Task.Run(async () =>
            {
                await using var fileStream = File.OpenRead(path!);
                await using var nonSeekable = new NonSeekableForwardStream(fileStream, maxBytesPerRead: 4096);
                return await sharedReader.ReadReplayAsync(nonSeekable);
            })))
            .ToArray();

        await Task.WhenAll(tasks.Select(t => t.task));

        foreach (var (index, task) in tasks)
        {
            var expected = baselines[index];
            var actual = await task;

            Assert.Equal(expected.Info.FileVersion, actual.Info.FileVersion);
            Assert.Equal(expected.Info.LengthInMs, actual.Info.LengthInMs);
            Assert.Equal(expected.Info.Changelist, actual.Info.Changelist);
            Assert.Equal(expected.Info.FriendlyName, actual.Info.FriendlyName);
            Assert.Equal(expected.Info.IsCompressed, actual.Info.IsCompressed);
            Assert.Equal(expected.Info.IsEncrypted, actual.Info.IsEncrypted);
            Assert.Equal(expected.Info.EncryptionKey.ToArray(), actual.Info.EncryptionKey.ToArray());

            Assert.Equal(expected.Header.Major, actual.Header.Major);
            Assert.Equal(expected.Header.Minor, actual.Header.Minor);
            Assert.Equal(expected.Header.Patch, actual.Header.Patch);
            Assert.Equal(expected.Header.Branch, actual.Header.Branch);
            Assert.Equal(expected.Header.EngineNetworkVersion, actual.Header.EngineNetworkVersion);
            Assert.Equal(expected.Header.NetworkVersion, actual.Header.NetworkVersion);
            Assert.Equal(expected.GameData.GameSessionId, actual.GameData.GameSessionId);

            var expectedPlayers = expected.PlayerData
                .OrderBy(p => p.Id)
                .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => (p.Id, p.PlayerId, p.PlayerName, p.TeamIndex, p.Placement, p.Kills, p.TeamKills, p.IsBot, p.IsReplayOwner))
                .ToArray();
            var actualPlayers = actual.PlayerData
                .OrderBy(p => p.Id)
                .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .Select(p => (p.Id, p.PlayerId, p.PlayerName, p.TeamIndex, p.Placement, p.Kills, p.TeamKills, p.IsBot, p.IsReplayOwner))
                .ToArray();
            Assert.Equal(expectedPlayers, actualPlayers);

            var expectedTeams = expected.TeamData
                .OrderBy(t => t.TeamIndex)
                .Select(t => (t.TeamIndex, t.Placement, t.TeamKills, t.PartyOwnerId, PlayerIds: string.Join(",", t.PlayerIds)))
                .ToArray();
            var actualTeams = actual.TeamData
                .OrderBy(t => t.TeamIndex)
                .Select(t => (t.TeamIndex, t.Placement, t.TeamKills, t.PartyOwnerId, PlayerIds: string.Join(",", t.PlayerIds)))
                .ToArray();
            Assert.Equal(expectedTeams, actualTeams);

            Assert.Equal(expected.Eliminations, actual.Eliminations);

            var expectedKillFeed = expected.KillFeed
                .Select(k => (k.PlayerId, k.PlayerName, k.FinisherOrDowner, k.DeathCause, k.IsDowned, k.IsRevived, k.Distance))
                .ToArray();
            var actualKillFeed = actual.KillFeed
                .Select(k => (k.PlayerId, k.PlayerName, k.FinisherOrDowner, k.DeathCause, k.IsDowned, k.IsRevived, k.Distance))
                .ToArray();
            Assert.Equal(expectedKillFeed, actualKillFeed);
        }
    }

    [Fact]
    public async Task ReadReplayAsync_TruncatedAndCancelledNonSeekableStreams_FailCleanlyAndReaderRemainsReusable()
    {
        var replayPath = FindSampleReplayPath("season11.replay");
        Assert.NotNull(replayPath);

        var services = new ServiceCollection();
        services.AddFortniteReplayReader(options => options.ParseMode = ParseMode.Minimal);

        using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IFortniteReplayReader>();

        var fullBytes = await File.ReadAllBytesAsync(replayPath!);

        // Truncated stream inside chunk payload
        await using (var truncatedBacking = new MemoryStream(fullBytes, 0, fullBytes.Length / 2, writable: false))
        await using (var truncated = new NonSeekableForwardStream(truncatedBacking))
        {
            await Assert.ThrowsAsync<EndOfStreamException>(() => reader.ReadReplayAsync(truncated));
        }

        // Cancellation triggered mid-stream after a few reads
        using (var cts = new CancellationTokenSource())
        await using (var backing = new MemoryStream(fullBytes, writable: false))
        await using (var cancelling = new NonSeekableForwardStream(backing, maxBytesPerRead: 1024, onReadCount: count =>
        {
            if (count == 3)
            {
                cts.Cancel();
            }
        }))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadReplayAsync(cancelling, cts.Token));
        }

        // Subsequent parse on the exact same reader instance must still succeed completely
        var recovered = await reader.ReadReplayAsync(replayPath!);
        Assert.NotEmpty(recovered.PlayerData);
        Assert.NotEmpty(recovered.Eliminations);
        Assert.NotNull(recovered.GameData.GameSessionId);
    }

    [Theory]
    [InlineData("chapter2season6_10.replay")]
    [InlineData("chapter5season5.replay")]
    public async Task ReadReplay_FullMode_PooledAndAsync_MatchFreshSequentialBaseline(string replayFileName)
    {
        var replayPath = FindSampleReplayPath(replayFileName);
        Assert.NotNull(replayPath);

        var baseline = new ReplayReader(logger: null, parseMode: ParseMode.Full).ReadReplay(replayPath!);
        Assert.NotEmpty(baseline.PlayerData);
        Assert.Contains(baseline.PlayerData, p => p.Locations.Count > 0);

        var services = new ServiceCollection();
        services.AddFortniteReplayReader(options => options.ParseMode = ParseMode.Full);
        using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IFortniteReplayReader>();

        var firstSync = reader.ReadReplay(replayPath!);
        var secondPooledSync = reader.ReadReplay(replayPath!);
        var asyncRun = await reader.ReadReplayAsync(replayPath!);

        AssertFullReplayEqual(baseline, firstSync);
        AssertFullReplayEqual(baseline, secondPooledSync);
        AssertFullReplayEqual(baseline, asyncRun);
    }

    private static void AssertFullReplayEqual(FortniteReplay expected, FortniteReplay actual)
    {
        Assert.Equal(expected.GameData.GameSessionId, actual.GameData.GameSessionId);
        Assert.Equal(expected.GameData.TotalTeams, actual.GameData.TotalTeams);
        Assert.Equal(expected.GameData.WinningTeam, actual.GameData.WinningTeam);
        Assert.Equal(expected.GameData.MaxPlayers, actual.GameData.MaxPlayers);

        Assert.Equal(expected.MapData.SafeZones.Count, actual.MapData.SafeZones.Count);
        Assert.Equal(expected.MapData.Llamas.Count, actual.MapData.Llamas.Count);
        Assert.Equal(expected.MapData.SupplyDrops.Count, actual.MapData.SupplyDrops.Count);
        Assert.Equal(expected.MapData.RebootVans.Count, actual.MapData.RebootVans.Count);

        var expectedPlayers = expected.PlayerData
            .OrderBy(p => p.Id)
            .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
            .Select(p => (
                p.Id,
                p.PlayerId,
                p.PlayerName,
                p.TeamIndex,
                p.Placement,
                p.Kills,
                LocationCount: p.Locations.Count,
                FirstLocX: p.Locations.Count > 0 ? p.Locations[0].ReplicatedMovement?.Location?.X : null,
                LastLocX: p.Locations.Count > 0 ? p.Locations[^1].ReplicatedMovement?.Location?.X : null))
            .ToArray();
        var actualPlayers = actual.PlayerData
            .OrderBy(p => p.Id)
            .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
            .Select(p => (
                p.Id,
                p.PlayerId,
                p.PlayerName,
                p.TeamIndex,
                p.Placement,
                p.Kills,
                LocationCount: p.Locations.Count,
                FirstLocX: p.Locations.Count > 0 ? p.Locations[0].ReplicatedMovement?.Location?.X : null,
                LastLocX: p.Locations.Count > 0 ? p.Locations[^1].ReplicatedMovement?.Location?.X : null))
            .ToArray();
        Assert.Equal(expectedPlayers, actualPlayers);

        Assert.Equal(expected.TeamData.Count, actual.TeamData.Count);
        Assert.Equal(expected.KillFeed.Count, actual.KillFeed.Count);
        Assert.Equal(expected.Eliminations.Count, actual.Eliminations.Count);
    }

    private sealed class NonSeekableForwardStream(
        Stream inner,
        int maxBytesPerRead = int.MaxValue,
        Action<int>? onReadCount = null) : Stream
    {
        private int _readCount;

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
            onReadCount?.Invoke(++_readCount);
            return inner.Read(buffer, offset, Math.Min(count, maxBytesPerRead));
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onReadCount?.Invoke(++_readCount);
            cancellationToken.ThrowIfCancellationRequested();
            var slice = buffer.Length > maxBytesPerRead ? buffer[..maxBytesPerRead] : buffer;
            return await inner.ReadAsync(slice, cancellationToken).ConfigureAwait(false);
        }
    }
}
