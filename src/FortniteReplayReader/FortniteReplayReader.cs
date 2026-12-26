using System.Buffers;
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
    private readonly IOodleDecompressor _oodleDecompressor;
    private readonly IReplayDecryptor _replayDecryptor;
    private readonly Func<IFortniteReplayBuilder> _builderFactory;
    private readonly IFortniteReplayBuilder? _fallbackBuilder;
    private readonly bool _canPoolParseSessions;

    [GeneratedRegex(@"\+\+Fortnite\+Release\-(?<major>\d+)\.(?<minor>\d*)")]
    private static partial Regex BranchRegex();

    private FortniteParseSession DefaultFortniteSession => (FortniteParseSession)DefaultSession;

    private sealed class FortniteParseSession(
        INetGuidCache netGuidCache,
        INetFieldParser netFieldParser,
        IFortniteReplayBuilder builder,
        bool rentPooledArrays = false)
        : ReplayParseSession(netGuidCache, netFieldParser, rentPooledArrays)
    {
        private string? _branch;

        public IFortniteReplayBuilder Builder { get; } = builder;
        public int Major { get; private set; }
        public int Minor { get; private set; }

        public string? Branch
        {
            get => _branch;
            set
            {
                (Major, Minor) = ParseBranch(value);
                _branch = value;
            }
        }

        public override void Reset()
        {
            base.Reset();
            Builder.Reset();
            Branch = null;
        }

        protected override void Complete()
        {
            base.Complete();
            Builder.Reset();
            Branch = null;
        }
    }

    [ActivatorUtilitiesConstructor]
    public ReplayReader(
        INetFieldTypeRegistry netFieldTypeRegistry,
        IOodleDecompressor oodleDecompressor,
        IReplayDecryptor replayDecryptor,
        IOptions<ReplayReaderOptions> options,
        ILogger<ReplayReader>? logger = null)
        : this(netFieldTypeRegistry, oodleDecompressor, replayDecryptor, options, logger, builderFactory: null)
    {
    }

    internal ReplayReader(
        INetFieldTypeRegistry netFieldTypeRegistry,
        IOodleDecompressor oodleDecompressor,
        IReplayDecryptor replayDecryptor,
        IOptions<ReplayReaderOptions> options,
        ILogger<ReplayReader>? logger,
        Func<IFortniteReplayBuilder>? builderFactory)
        : base(logger, netFieldTypeRegistry, options)
    {
        ArgumentNullException.ThrowIfNull(oodleDecompressor);
        ArgumentNullException.ThrowIfNull(replayDecryptor);

        _oodleDecompressor = oodleDecompressor;
        _replayDecryptor = replayDecryptor;
        _canPoolParseSessions = builderFactory is null;
        _builderFactory = builderFactory ?? (static () => new FortniteReplayBuilder());
    }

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
        _fallbackBuilder = builder;
        _builderFactory = static () => new FortniteReplayBuilder();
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
        _canPoolParseSessions = true;
        _builderFactory = static () => new FortniteReplayBuilder();
    }

    protected override bool CanPoolParseSessions => _canPoolParseSessions && base.CanPoolParseSessions;

    public int Major => DefaultFortniteSession.Major;
    public int Minor => DefaultFortniteSession.Minor;

    public string? Branch
    {
        get => DefaultFortniteSession.Branch;
        set => DefaultFortniteSession.Branch = value;
    }

    private static (int Major, int Minor) ParseBranch(string? branch)
    {
        if (branch is null)
        {
            return (0, 0);
        }

        var result = BranchRegex().Match(branch);
        if (!result.Success)
        {
            return (0, 0);
        }

        var major = int.Parse(result.Groups["major"].Value, CultureInfo.InvariantCulture);
        var minor = int.TryParse(result.Groups["minor"].Value, CultureInfo.InvariantCulture, out int parsedMinor) ? parsedMinor : 0;
        return (major, minor);
    }

    protected override ReplayParseSession CreateParseSession()
    {
        var (guidCache, fieldParser) = CreateSessionServices();
        return new FortniteParseSession(guidCache, fieldParser, _builderFactory(), rentPooledArrays: true);
    }

    protected override ReplayParseSession CreateDefaultSession()
    {
        var (guidCache, fieldParser) = CreateDefaultSessionServices();
        return new FortniteParseSession(guidCache, fieldParser, _fallbackBuilder ?? _builderFactory());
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

        using var archive = Unreal.Core.BinaryReader.FromStreamPooled(stream);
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
            bufferSize: 65536,
            useAsync: true);

        return await ReadReplayAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public override Task<FortniteReplay> ReadReplayAsync(Stream stream, CancellationToken cancellationToken = default)
        => base.ReadReplayAsync(stream, cancellationToken);

    protected override FortniteReplay FinalizeReplay(ReplayParseSession session)
        => ((FortniteParseSession)session).Builder.Build(session.Replay);

    internal void SetReplayForTest(FortniteReplay replay) => Replay = replay;

    internal FArchive DecryptBufferForTest(FArchive archive, int size) => DecryptBuffer(archive, size, DefaultFortniteSession);

    internal void ReadEventForTest(FArchive archive) => ReadEvent(archive, DefaultFortniteSession);

    protected override void OnChannelOpened(uint channelIndex, NetworkGUID? actor)
        => OnChannelOpened(DefaultFortniteSession, channelIndex, actor);

    protected override void OnChannelOpened(ReplayParseSession session, uint channelIndex, NetworkGUID? actor)
    {
        if (actor is { } guid)
        {
            ((FortniteParseSession)session).Builder.AddActorChannel(channelIndex, guid.Value);
        }
    }

    protected override void OnChannelClosed(uint channelIndex, NetworkGUID? actor)
        => OnChannelClosed(DefaultFortniteSession, channelIndex, actor);

    protected override void OnChannelClosed(ReplayParseSession session, uint channelIndex, NetworkGUID? actor)
    {
        if (actor != null)
        {
            ((FortniteParseSession)session).Builder.RemoveChannel(channelIndex);
        }
    }

    protected override void OnNetDeltaRead(uint channelIndex, NetDeltaUpdate update)
        => OnNetDeltaRead(DefaultFortniteSession, channelIndex, update);

    protected override void OnNetDeltaRead(ReplayParseSession session, uint channelIndex, NetDeltaUpdate update)
    {
        var builder = ((FortniteParseSession)session).Builder;
        switch (update.Export)
        {
            case ActiveGameplayModifier modifier:
                builder.UpdateGameplayModifiers(modifier);
                break;
            case SpawnMachineRepData spawnMachine:
                builder.UpdateRebootVan(channelIndex, spawnMachine);
                break;
        }
    }

    protected override void OnExportRead(uint channelIndex, INetFieldExportGroup? exportGroup)
        => OnExportRead(DefaultFortniteSession, channelIndex, exportGroup);

    protected override void OnExportRead(ReplayParseSession session, uint channelIndex, INetFieldExportGroup? exportGroup)
    {
        var builder = ((FortniteParseSession)session).Builder;
        switch (exportGroup)
        {
            case GameState state:
                builder.UpdateGameState(state);
                break;
            case PlaylistInfo playlist:
                builder.UpdatePlaylistInfo(playlist);
                break;
            case FortPlayerState state:
                builder.UpdatePlayerState(channelIndex, state);
                break;
            case PlayerPawn pawn:
                builder.UpdatePlayerPawn(channelIndex, pawn);
                break;
            case SafeZoneIndicator safeZone:
                builder.UpdateSafeZones(safeZone);
                break;
            case SupplyDropLlama llama:
                builder.UpdateLlama(channelIndex, llama);
                break;
            case Models.NetFieldExports.SupplyDrop drop:
                builder.UpdateSupplyDrop(channelIndex, drop);
                break;
            case FortPoiManager poiManager:
                builder.UpdatePoiManager(poiManager);
                break;
            case BaseWeapon weapon:
                builder.UpdateWeapon(channelIndex, weapon);
                break;
        }
    }

    protected override void OnExternalDataRead(uint channelIndex, IExternalData? externalData)
        => OnExternalDataRead(DefaultFortniteSession, channelIndex, externalData);

    protected override void OnExternalDataRead(ReplayParseSession session, uint channelIndex, IExternalData? externalData)
    {
        // TODO: at the very least, only use PlayerNameData when handle and netfieldgroup match...
        if (externalData != null)
        {
            ((FortniteParseSession)session).Builder.UpdatePrivateName(channelIndex, new PlayerNameData(externalData.Archive));
        }
    }

    protected override void ReadReplayHeader(FArchive archive, ReplayParseSession session)
    {
        base.ReadReplayHeader(archive, session);
        ((FortniteParseSession)session).Branch = session.Replay.Header.Branch;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L363
    /// </summary>
    protected override void ReadEvent(FArchive archive, ReplayParseSession session)
    {
        var fortniteSession = (FortniteParseSession)session;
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

        using var decryptedArchive = DecryptBuffer(archive, info.SizeInBytes, session);

        if (info.Group == ReplayEventTypes.PLAYER_ELIMINATION)
        {
            var elimination = ParseElimination(decryptedArchive, info, fortniteSession.Major, fortniteSession.Minor);
            session.Replay.AddElimination(elimination);
            return;
        }

        if (info.Metadata == ReplayEventTypes.MATCH_STATS)
        {
            session.Replay.Stats = ParseMatchStats(decryptedArchive, info);
            return;
        }

        if (info.Metadata == ReplayEventTypes.TEAM_STATS)
        {
            session.Replay.TeamStats = ParseTeamStats(decryptedArchive, info);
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
        => ParseElimination(archive, info, Major, Minor);

    internal PlayerElimination ParseElimination(FArchive archive, EventInfo info, int major, int minor)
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
                if (major <= 4 && minor < 2)
                {
                    //12 bytes including version int. Always all 0s
                    archive.SkipBytes(8);
                }
                else if (major == 4 && minor <= 2)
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

    protected override FArchive DecryptBuffer(FArchive archive, int size, ReplayParseSession session)
    {
        if (!session.Replay.Info.IsEncrypted)
        {
            return new Unreal.Core.BinaryReader(archive.ReadMemory(size))
            {
                EngineNetworkVersion = session.Replay.Header.EngineNetworkVersion,
                NetworkVersion = session.Replay.Header.NetworkVersion,
                ReplayHeaderFlags = session.Replay.Header.Flags,
                ReplayVersion = session.Replay.Info.FileVersion
            };
        }

        var encryptedBytes = archive.ReadMemory(size);
        if (encryptedBytes.IsEmpty)
        {
            return new Unreal.Core.BinaryReader(ReadOnlyMemory<byte>.Empty)
            {
                EngineNetworkVersion = archive.EngineNetworkVersion,
                NetworkVersion = archive.NetworkVersion,
                ReplayHeaderFlags = archive.ReplayHeaderFlags,
                ReplayVersion = archive.ReplayVersion
            };
        }

        var rented = ArrayPool<byte>.Shared.Rent(encryptedBytes.Length);
        try
        {
            var written = _replayDecryptor.Decrypt(encryptedBytes.Span, session.Replay.Info.EncryptionKey.Span, rented.AsSpan(0, encryptedBytes.Length));
            return new Unreal.Core.BinaryReader(rented, written, returnToPool: true)
            {
                EngineNetworkVersion = archive.EngineNetworkVersion,
                NetworkVersion = archive.NetworkVersion,
                ReplayHeaderFlags = archive.ReplayHeaderFlags,
                ReplayVersion = archive.ReplayVersion
            };
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rented);
            throw;
        }
    }

    protected override FArchive Decompress(FArchive archive, ReplayParseSession session)
    {
        if (!session.Replay.Info.IsCompressed)
        {
            return archive;
        }

        var decompressedSize = archive.ReadInt32();
        var compressedSize = archive.ReadInt32();
        var compressedBuffer = archive.ReadBytes(compressedSize);

        _logger?.LogDebug("Decompressed archive from {CompressedSize} to {DecompressedSize}.", compressedSize, decompressedSize);
        if (decompressedSize <= 0)
        {
            var empty = _oodleDecompressor.DecompressReplayData(compressedBuffer, decompressedSize);
            return new Unreal.Core.BinaryReader(empty)
            {
                EngineNetworkVersion = archive.EngineNetworkVersion,
                NetworkVersion = archive.NetworkVersion,
                ReplayHeaderFlags = archive.ReplayHeaderFlags,
                ReplayVersion = archive.ReplayVersion
            };
        }

        var rented = ArrayPool<byte>.Shared.Rent(decompressedSize);
        try
        {
            _oodleDecompressor.DecompressReplayData(compressedBuffer, rented.AsSpan(0, decompressedSize));
            return new Unreal.Core.BinaryReader(rented, decompressedSize, returnToPool: true)
            {
                EngineNetworkVersion = archive.EngineNetworkVersion,
                NetworkVersion = archive.NetworkVersion,
                ReplayHeaderFlags = archive.ReplayHeaderFlags,
                ReplayVersion = archive.ReplayVersion
            };
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rented);
            throw;
        }
    }
}
