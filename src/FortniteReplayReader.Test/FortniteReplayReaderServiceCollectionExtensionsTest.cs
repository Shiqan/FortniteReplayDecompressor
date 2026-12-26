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

        using var provider = services.BuildServiceProvider();

        var reader1 = provider.GetRequiredService<IFortniteReplayReader>();
        var reader2 = provider.GetRequiredService<IReplayReader<FortniteReplay>>();
        var builder = provider.GetRequiredService<IFortniteReplayBuilder>();
        var oodle = provider.GetRequiredService<IOodleDecompressor>();
        var decryptor = provider.GetRequiredService<IReplayDecryptor>();
        var registry = provider.GetRequiredService<INetFieldTypeRegistry>();
        var options = provider.GetRequiredService<IOptions<ReplayReaderOptions>>();

        Assert.NotNull(reader1);
        Assert.NotNull(reader2);
        Assert.NotSame(reader1, reader2);
        Assert.NotNull(builder);
        Assert.NotNull(oodle);
        Assert.NotNull(decryptor);
        Assert.Equal(ParseMode.Normal, options.Value.ParseMode);
        Assert.Contains(typeof(HealthSet), registry.IgnoredTypes);
        Assert.False(registry.WillReadType("/Script/FortniteGame.FortRegenHealthSet"));
        Assert.True(registry.WillReadType("/Game/Athena/Athena_GameState.Athena_GameState_C"));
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
}
