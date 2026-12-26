using System.Globalization;
using System.Text.RegularExpressions;
using FortniteReplayReader.Contracts;
using FortniteReplayReader.Exceptions;
using FortniteReplayReader.Extensions;
using FortniteReplayReader.Models;
using FortniteReplayReader.Models.Enums;
using FortniteReplayReader.Models.Events;
using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Weapons;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Unreal.Core;
using Unreal.Core.Contracts;
using Unreal.Core.Exceptions;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;
using Unreal.Encryption;
using Unreal.Encryption.Contracts;

namespace FortniteReplayReader;

public sealed partial class ReplayReader : Unreal.Core.ReplayReader<FortniteReplay>, IFortniteReplayReader
{
    private readonly IFortniteReplayBuilder _builder;
    private readonly IOodleDecompressor _oodleDecompressor;
    private readonly IReplayDecryptor _replayDecryptor;
    private string? _branch;

    [GeneratedRegex(@"\+\+Fortnite\+Release\-(?<major>\d+)\.(?<minor>\d*)")]
    private static partial Regex BranchRegex();

    [ActivatorUtilitiesConstructor]
    public ReplayReader(
        INetGuidCache netGuidCache,
        INetFieldParser netFieldParser,
        IOodleDecompressor oodleDecompressor,
        IReplayDecryptor replayDecryptor,
        IFortniteReplayBuilder builder,
        IOptions<ReplayReaderOptions> options,
        ILogger<ReplayReader>? logger = null)
        : base(logger, netGuidCache, netFieldParser, options)
    {
        ArgumentNullException.ThrowIfNull(oodleDecompressor);
        ArgumentNullException.ThrowIfNull(replayDecryptor);
        ArgumentNullException.ThrowIfNull(builder);

        _oodleDecompressor = oodleDecompressor;
        _replayDecryptor = replayDecryptor;
        _builder = builder;
    }

    public ReplayReader()
        : this(logger: null, parseMode: ParseMode.Minimal, ignoredExportGroups: null)
    {
    }

    public ReplayReader(ILogger? logger, ParseMode parseMode)
        : this(logger, parseMode, ignoredExportGroups: null)
    {
    }

    /// <param name="ignoredExportGroups">Export group types (for example <c>typeof(HealthSet)</c>) that are skipped while parsing.</param>
    public ReplayReader(ILogger? logger, ParseMode parseMode, IReadOnlySet<Type>? ignoredExportGroups)
        : base(logger, parseMode, ignoredExportGroups)
    {
        _oodleDecompressor = new OodleDecompressor();
        _replayDecryptor = new AesReplayDecryptor();
        _builder = new FortniteReplayBuilder();
    }

    public int Major { get; private set; }
    public int Minor { get; private set; }

    public string? Branch
    {
        get => _branch;
        set
        {
            Major = 0;
            Minor = 0;

            if (value is not null)
            {
                var result = BranchRegex().Match(value);
                if (result.Success)
                {
                    Major = int.Parse(result.Groups["major"].Value, CultureInfo.InvariantCulture);
                    Minor = int.TryParse(result.Groups["minor"].Value, CultureInfo.InvariantCulture, out int minor) ? minor : 0;
                }
            }

            _branch = value;
        }
    }

    public FortniteReplay ReadReplay(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        using var stream = File.OpenRead(fileName);
        return ReadReplay(stream);
    }

    public FortniteReplay ReadReplay(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var archive = new Unreal.Core.BinaryReader(stream);
        return ReadReplay(archive);
    }

    public FortniteReplay ReadReplay(ReadOnlyMemory<byte> replayBytes)
    {
        using var archive = new Unreal.Core.BinaryReader(replayBytes);
        return ReadReplay(archive);
    }

    public async Task<FortniteReplay> ReadReplayAsync(string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        await using var stream = new FileStream(
            fileName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        return await ReadReplayAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FortniteReplay> ReadReplayAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        if (stream is MemoryStream existingMemoryStream && existingMemoryStream.TryGetBuffer(out ArraySegment<byte> buffer))
        {
            var position = (int)existingMemoryStream.Position;
            if (position >= existingMemoryStream.Length)
            {
                return ReadReplay(ReadOnlyMemory<byte>.Empty);
            }

            return ReadReplay(buffer.AsMemory(position, (int)(existingMemoryStream.Length - position)));
        }

        var initialCapacity = stream.CanSeek
            ? (int)Math.Clamp(stream.Length - stream.Position, 0, int.MaxValue)
            : 0;
        using var bufferStream = initialCapacity > 0 ? new MemoryStream(initialCapacity) : new MemoryStream();
        await stream.CopyToAsync(bufferStream, cancellationToken).ConfigureAwait(false);

        return ReadReplay(bufferStream.TryGetBuffer(out ArraySegment<byte> copied)
            ? copied.AsMemory()
            : bufferStream.ToArray().AsMemory());
    }

    public override FortniteReplay ReadReplay(FArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        Branch = null;
        _builder.Reset();

        try
        {
            base.ReadReplay(archive);
            return _builder.Build(Replay);
        }
        finally
        {
            _builder.Reset();
        }
    }

    internal void SetReplayForTest(FortniteReplay replay) => Replay = replay;

    internal FArchive DecryptBufferForTest(FArchive archive, int size) => DecryptBuffer(archive, size);

    internal void ReadEventForTest(FArchive archive) => ReadEvent(archive);

    protected override void OnChannelOpened(uint channelIndex, NetworkGUID? actor)
    {
        if (actor is { } guid)
        {
            _builder.AddActorChannel(channelIndex, guid.Value);
        }
    }

    protected override void OnChannelClosed(uint channelIndex, NetworkGUID? actor)
    {
        if (actor != null)
        {
            _builder.RemoveChannel(channelIndex);
        }
    }

    protected override void OnNetDeltaRead(uint channelIndex, NetDeltaUpdate update)
    {
        switch (update.Export)
        {
            case ActiveGameplayModifier modifier:
                _builder.UpdateGameplayModifiers(modifier);
                break;
            case SpawnMachineRepData spawnMachine:
                _builder.UpdateRebootVan(channelIndex, spawnMachine);
                break;
        }
    }

    protected override void OnExportRead(uint channelIndex, INetFieldExportGroup? exportGroup)
    {
        switch (exportGroup)
        {
            case GameState state:
                _builder.UpdateGameState(state);
                break;
            case PlaylistInfo playlist:
                _builder.UpdatePlaylistInfo(playlist);
                break;
            case FortPlayerState state:
                _builder.UpdatePlayerState(channelIndex, state);
                break;
            case PlayerPawn pawn:
                _builder.UpdatePlayerPawn(channelIndex, pawn);
                break;
            case SafeZoneIndicator safeZone:
                _builder.UpdateSafeZones(safeZone);
                break;
            case SupplyDropLlama llama:
                _builder.UpdateLlama(channelIndex, llama);
                break;
            case Models.NetFieldExports.SupplyDrop drop:
                _builder.UpdateSupplyDrop(channelIndex, drop);
                break;
            case FortPoiManager poiManager:
                _builder.UpdatePoiManager(poiManager);
                break;
            case BaseWeapon weapon:
                _builder.UpdateWeapon(channelIndex, weapon);
                break;
        }
    }

    protected override void OnExternalDataRead(uint channelIndex, IExternalData? externalData)
    {
        // TODO: at the very least, only use PlayerNameData when handle and netfieldgroup match...
        if (externalData != null)
        {
            _builder.UpdatePrivateName(channelIndex, new PlayerNameData(externalData.Archive));
        }
    }

    protected override void ReadReplayHeader(FArchive archive)
    {
        base.ReadReplayHeader(archive);
        Branch = Replay.Header.Branch;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L363
    /// </summary>
    protected override void ReadEvent(FArchive archive)
    {
        var info = new EventInfo
        {
            Id = archive.ReadFString(),
            Group = archive.ReadFString(),
            Metadata = archive.ReadFString(),
            StartTime = archive.ReadUInt32(),
            EndTime = archive.ReadUInt32(),
            SizeInBytes = archive.ReadInt32()
        };

        _logger?.LogDebug("Encountered event {Group} ({Metadata}) at {StartTime} of size {SizeInBytes}", info.Group, info.Metadata, info.StartTime, info.SizeInBytes);

        using var decryptedArchive = DecryptBuffer(archive, info.SizeInBytes);

        if (info.Group == ReplayEventTypes.PLAYER_ELIMINATION)
        {
            var elimination = ParseElimination(decryptedArchive, info);
            Replay.AddElimination(elimination);
            return;
        }

        if (info.Metadata == ReplayEventTypes.MATCH_STATS)
        {
            Replay.Stats = ParseMatchStats(decryptedArchive, info);
            return;
        }

        if (info.Metadata == ReplayEventTypes.TEAM_STATS)
        {
            Replay.TeamStats = ParseTeamStats(decryptedArchive, info);
            return;
        }

        if (info.Metadata == ReplayEventTypes.ENCRYPTION_KEY)
        {
            ParseEncryptionKeyEvent(decryptedArchive, info);
            return;
        }

        _logger?.LogDebug("Unknown event {Group} ({Metadata}) of size {SizeInBytes}", info.Group, info.Metadata, info.SizeInBytes);
        if (IsDebugMode)
        {
            throw new UnknownEventException($"Unknown event {info.Group} ({info.Metadata}) of size {info.SizeInBytes}");
        }
    }

    internal EncryptionKey ParseEncryptionKeyEvent(FArchive archive, EventInfo info) => new()
    {
        Info = info,
        Key = archive.ReadBytesToString(32)
    };

    internal TeamStats ParseTeamStats(FArchive archive, EventInfo info) => new()
    {
        Info = info,
        Unknown = archive.ReadUInt32(),
        Position = archive.ReadUInt32(),
        TotalPlayers = archive.ReadUInt32()
    };

    internal Stats ParseMatchStats(FArchive archive, EventInfo info) => new()
    {
        Info = info,
        Unknown = archive.ReadUInt32(),
        Accuracy = archive.ReadSingle(),
        Assists = archive.ReadUInt32(),
        Eliminations = archive.ReadUInt32(),
        WeaponDamage = archive.ReadUInt32(),
        OtherDamage = archive.ReadUInt32(),
        Revives = archive.ReadUInt32(),
        DamageTaken = archive.ReadUInt32(),
        DamageToStructures = archive.ReadUInt32(),
        MaterialsGathered = archive.ReadUInt32(),
        MaterialsUsed = archive.ReadUInt32(),
        TotalTraveled = archive.ReadUInt32()
    };

    internal PlayerElimination ParseElimination(FArchive archive, EventInfo info)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(info);

        try
        {
            var elim = new PlayerElimination
            {
                Info = info,
            };

            var version = archive.ReadInt32();

            if (version >= 3)
            {
                // unknown
                archive.SkipBytes(1);

                if (version >= 6)
                {
                    elim.EliminatedInfo.Rotation = archive.ReadFQuat();
                    elim.EliminatedInfo.Location = archive.ReadFVector();
                    elim.EliminatedInfo.Scale = archive.ReadFVector();
                }

                elim.EliminatorInfo.Rotation = archive.ReadFQuat();
                elim.EliminatorInfo.Location = archive.ReadFVector();
                elim.EliminatorInfo.Scale = archive.ReadFVector();
            }
            else
            {
                if (Major <= 4 && Minor < 2)
                {
                    //12 bytes including version int. Always all 0s
                    archive.SkipBytes(8);
                }
                else if (Major == 4 && Minor <= 2)
                {
                    //Likely transform data with version being part of it, but don't have a replay to verify
                    archive.SkipBytes(36);
                }
            }

            if ((int)archive.EngineNetworkVersion >= 34)
            {
                archive.SkipBytes(80);
            }

            ParsePlayer(archive, elim.EliminatedInfo, version);
            ParsePlayer(archive, elim.EliminatorInfo, version);

            elim.GunType = archive.ReadByte();
            elim.Knocked = archive.ReadUInt32AsBoolean();
            elim.Time = info.StartTime.MillisecondsToTimeStamp();
            return elim;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error while parsing PlayerElimination at timestamp {StartTime}", info.StartTime);
            throw new PlayerEliminationException($"Error while parsing PlayerElimination at timestamp {info.StartTime}", ex);
        }
    }

    private void ParsePlayer(FArchive archive, PlayerEliminationInfo info, int version)
    {
        if (version < 6)
        {
            info.Id = archive.ReadFString();
            return;
        }

        info.PlayerType = archive.ReadByteAsEnum<PlayerTypes>();
        info.Id = info.PlayerType switch
        {
            PlayerTypes.BOT => "Bot",
            PlayerTypes.NAMED_BOT => archive.ReadFString(),
            PlayerTypes.PLAYER => archive.ReadGUID(archive.ReadByte()),
            _ => string.Empty
        };
    }

    protected override FArchive DecryptBuffer(FArchive archive, int size)
    {
        if (!Replay.Info.IsEncrypted)
        {
            return new Unreal.Core.BinaryReader(archive.ReadMemory(size))
            {
                EngineNetworkVersion = Replay.Header.EngineNetworkVersion,
                NetworkVersion = Replay.Header.NetworkVersion,
                ReplayHeaderFlags = Replay.Header.Flags,
                ReplayVersion = Replay.Info.FileVersion
            };
        }

        var encryptedBytes = archive.ReadMemory(size);
        var decrypted = _replayDecryptor.Decrypt(encryptedBytes.Span, Replay.Info.EncryptionKey.Span);

        return new Unreal.Core.BinaryReader(decrypted)
        {
            EngineNetworkVersion = archive.EngineNetworkVersion,
            NetworkVersion = archive.NetworkVersion,
            ReplayHeaderFlags = archive.ReplayHeaderFlags,
            ReplayVersion = archive.ReplayVersion
        };
    }

    protected override FArchive Decompress(FArchive archive)
    {
        if (!Replay.Info.IsCompressed)
        {
            return archive;
        }

        var decompressedSize = archive.ReadInt32();
        var compressedSize = archive.ReadInt32();
        var compressedBuffer = archive.ReadBytes(compressedSize);

        _logger?.LogDebug("Decompressed archive from {CompressedSize} to {DecompressedSize}.", compressedSize, decompressedSize);
        var output = _oodleDecompressor.DecompressReplayData(compressedBuffer, decompressedSize);

        return new Unreal.Core.BinaryReader(output)
        {
            EngineNetworkVersion = archive.EngineNetworkVersion,
            NetworkVersion = archive.NetworkVersion,
            ReplayHeaderFlags = archive.ReplayHeaderFlags,
            ReplayVersion = archive.ReplayVersion
        };
    }
}
