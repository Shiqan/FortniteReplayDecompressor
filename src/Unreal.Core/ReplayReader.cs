using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Unreal.Core.Contracts;
using Unreal.Core.Exceptions;
using Unreal.Core.Extensions;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// Abstract base class implementation of default UE replays.
/// </summary>
/// <typeparam name="T"></typeparam>
public abstract class ReplayReader<T> : IReplayReader<T> where T : Replay, new()
{
    /// <summary>
    /// const int32 UNetConnection::DEFAULT_MAX_CHANNEL_SIZE = 32767;
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#L84
    /// </summary>
    protected const int DefaultMaxChannelSize = 32767;

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L59
    /// </summary>
    protected const uint FileMagic = 0x1CA2E27F;

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/811c1ce579564fa92ecc22d9b70cbe9c8a8e4b9a/Engine/Source/Runtime/Engine/Classes/Engine/DemoNetDriver.h#L107
    /// </summary>
    protected const uint NetworkMagic = 0x2CF5A13D;

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/811c1ce579564fa92ecc22d9b70cbe9c8a8e4b9a/Engine/Source/Runtime/Engine/Classes/Engine/DemoNetDriver.h#L111
    /// </summary>
    protected const uint MetadataMagic = 0x3D06B24E;

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L83
    /// </summary>
    protected const int MaxPacketSizeInBits = 16384; // 2 * 1024 * 8

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#L1669
    /// </summary>
    protected const int OLD_MAX_ACTOR_CHANNELS = 10240;

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1027
    /// </summary>
    protected const int MAX_GUID_COUNT = 2048;

    protected readonly ILogger? _logger;
    protected readonly ParseMode _parseMode;
    protected bool IsDebugMode => _parseMode == ParseMode.Debug;

    protected readonly INetFieldTypeRegistry? _netFieldTypeRegistry;
    private readonly INetGuidCache? _fallbackGuidCache;
    private readonly INetFieldParser? _fallbackFieldParser;
    private readonly bool _useDirectPacketPipeline;
    private readonly ConcurrentQueue<ReplayParseSession> _sessionPool = new();
    private int _pooledSessionCount;
    private const int MaxPooledSessions = 16;
    private ReplayParseSession? _defaultSession;

    /// <summary>
    /// Gets the fallback parsing session used when individual parsing methods are invoked directly (for example in unit tests).
    /// Concurrent <see cref="ReadReplay(FArchive)"/> calls do not access this session.
    /// </summary>
    protected ReplayParseSession DefaultSession =>
        LazyInitializer.EnsureInitialized(ref _defaultSession, CreateDefaultSession);

    protected T Replay
    {
        get => DefaultSession.Replay;
        set => DefaultSession.Replay = value;
    }

    /// <summary>
    /// Replay time (in seconds) of the demo frame that is currently being read on the default session.
    /// </summary>
    protected float CurrentTimeSeconds => DefaultSession.CurrentTimeSeconds;

    protected INetGuidCache _netGuidCache => DefaultSession.NetGuidCache;
    protected INetFieldParser _netFieldParser => DefaultSession.NetFieldParser;

    /// <summary>
    /// Received channels during replay parsing on the default session.
    /// </summary>
    protected UChannel?[] Channels
    {
        get => DefaultSession.Channels;
        set => DefaultSession.Channels = value;
    }

    /// <summary>
    /// Holds isolated per-replay mutable parsing state so a single <see cref="ReplayReader{T}"/> instance can safely parse replays concurrently.
    /// </summary>
    protected internal class ReplayParseSession
    {
        private bool _returnsPooledArrays;

        public ReplayParseSession(INetGuidCache netGuidCache, INetFieldParser netFieldParser)
            : this(netGuidCache, netFieldParser, rentPooledArrays: false)
        {
        }

        protected internal ReplayParseSession(INetGuidCache netGuidCache, INetFieldParser netFieldParser, bool rentPooledArrays)
        {
            ArgumentNullException.ThrowIfNull(netGuidCache);
            ArgumentNullException.ThrowIfNull(netFieldParser);

            NetGuidCache = netGuidCache;
            NetFieldParser = netFieldParser;
            _returnsPooledArrays = rentPooledArrays;

            if (rentPooledArrays)
            {
                Channels = ArrayPool<UChannel?>.Shared.Rent(DefaultMaxChannelSize);
                Array.Clear(Channels);
                IgnoringChannels = ArrayPool<uint?>.Shared.Rent(DefaultMaxChannelSize);
                Array.Clear(IgnoringChannels);
            }
            else
            {
                Channels = new UChannel[DefaultMaxChannelSize];
                IgnoringChannels = new uint?[DefaultMaxChannelSize];
            }
        }

        public T Replay { get; set; } = new();

        /// <summary>
        /// Replay time (in seconds) of the demo frame that is currently being read.
        /// </summary>
        public float CurrentTimeSeconds { get; internal set; }

        public INetGuidCache NetGuidCache { get; }
        public INetFieldParser NetFieldParser { get; }

        internal int ReplayDataIndex { get; set; }
        internal int CheckpointIndex { get; set; }
        internal int PacketIndex { get; set; }
        internal int BunchIndex { get; set; }

        internal int InPacketId { get; set; }
        internal DataBunch? PartialBunch { get; set; }
        internal byte[] PartialBunchBuffer { get; set; } = new byte[4096];
        internal int PartialBunchByteLength { get; set; }
        internal NetBitReader PartialBunchReader { get; } = new();
        internal byte[] PartialChunkBuffer { get; set; } = new byte[4096];
        internal NetBitReader PartialChunkReader { get; } = new();
        internal DataBunch PartialBunchScratch { get; } = new();

        // Allocated once per replay session
        internal DataBunch CurrentBunch { get; } = new();
        internal NetBitReader PacketReader { get; } = new();
        internal NetBitReader ExportReader { get; } = new();
        internal NetBitReader CmdReader { get; } = new();
        internal NetDeltaUpdate DeltaUpdate { get; } = new();

        /// <summary>
        /// Index of latest received bunch sequence.
        /// </summary>
        internal int InReliable { get; set; }

        /// <summary>
        /// Received channels during replay parsing.
        /// </summary>
        public UChannel?[] Channels { get; internal set; }

        /// <summary>
        /// Tracks channels that we should ignore when handling special demo data.
        /// </summary>
        internal uint?[] IgnoringChannels { get; set; } // channel index, actorguid

        /// <summary>
        /// Resets all mutable state held by this parsing session.
        /// </summary>
        public virtual void Reset()
        {
            InReliable = 0;
            Array.Clear(Channels);
            Array.Clear(IgnoringChannels);

            ReplayDataIndex = 0;
            CheckpointIndex = 0;
            PacketIndex = 0;
            BunchIndex = 0;
            InPacketId = 0;
            PartialBunch = null;
            PartialBunchByteLength = 0;
            CurrentTimeSeconds = 0;

            NetGuidCache.Cleanup();
        }

        internal void ResetForReuse()
        {
            Replay = new();
            (NetFieldParser as NetFieldParser)?.Reset();
            Reset();
        }

        protected internal virtual void Complete()
        {
            if (_returnsPooledArrays)
            {
                _returnsPooledArrays = false;

                var channels = Channels;
                Channels = [];
                ArrayPool<UChannel?>.Shared.Return(channels, clearArray: true);

                var ignoring = IgnoringChannels;
                IgnoringChannels = [];
                ArrayPool<uint?>.Shared.Return(ignoring, clearArray: true);

                NetGuidCache.Cleanup();
                return;
            }

            Reset();
        }
    }

    protected ReplayReader(ILogger? logger, ParseMode mode)
        : this(logger, mode, ignoredExportGroups: null)
    {
    }

    /// <param name="ignoredExportGroups">Export group types that are skipped while parsing, see <see cref="NetFieldParser"/>.</param>
    protected ReplayReader(ILogger? logger, ParseMode mode, IReadOnlySet<Type>? ignoredExportGroups)
    {
        _logger = logger;
        _parseMode = mode;
        _netFieldTypeRegistry = NetFieldTypeRegistry.FromAssemblies([typeof(ReplayReader<>).Assembly, GetType().Assembly], mode, ignoredExportGroups);
        _useDirectPacketPipeline = !HasPacketDispatchOverrides();
    }

    protected ReplayReader(
        ILogger? logger,
        INetFieldTypeRegistry netFieldTypeRegistry,
        IOptions<ReplayReaderOptions> options)
    {
        ArgumentNullException.ThrowIfNull(netFieldTypeRegistry);
        ArgumentNullException.ThrowIfNull(options);

        _logger = logger;
        _parseMode = options.Value.ParseMode;
        _netFieldTypeRegistry = netFieldTypeRegistry;
        _useDirectPacketPipeline = !HasPacketDispatchOverrides();
    }

    protected ReplayReader(
        ILogger? logger,
        INetGuidCache netGuidCache,
        INetFieldParser netFieldParser,
        IOptions<ReplayReaderOptions> options)
    {
        ArgumentNullException.ThrowIfNull(netGuidCache);
        ArgumentNullException.ThrowIfNull(netFieldParser);
        ArgumentNullException.ThrowIfNull(options);

        _logger = logger;
        _parseMode = options.Value.ParseMode;
        _fallbackGuidCache = netGuidCache;
        _fallbackFieldParser = netFieldParser;
        _useDirectPacketPipeline = !HasPacketDispatchOverrides();
    }

    private bool HasPacketDispatchOverrides()
    {
        var baseType = typeof(ReplayReader<T>);
        var derivedType = GetType();
        if (derivedType == baseType)
        {
            return false;
        }

        foreach (var method in derivedType.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
        {
            if (method.DeclaringType == baseType || method.GetBaseDefinition().DeclaringType != baseType)
            {
                continue;
            }

            switch (method.Name)
            {
                case nameof(ReadDemoFrameIntoPlaybackPackets):
                case nameof(ReadPacket):
                case nameof(ReceivedRawPacket):
                case nameof(ReceivedPacket):
                case nameof(ReceivedRawBunch):
                case nameof(ReceivedNextBunch):
                case nameof(ReceivedSequencedBunch):
                case nameof(ReceivedActorBunch):
                case nameof(ProcessBunch):
                case nameof(ReadContentBlockPayload):
                case nameof(ReadContentBlockHeader):
                case nameof(ReceivedReplicatorBunch):
                case nameof(ReceiveProperties):
                case nameof(ReadFieldHeaderAndPayload):
                case nameof(ReceiveCustomProperty):
                case nameof(ReceiveCustomDeltaProperty):
                case nameof(NetDeltaSerialize):
                case nameof(ReceivedRPC):
                case nameof(ReceiveExternalData):
                case nameof(ReceiveNetGUIDBunch):
                    return true;
            }
        }

        return false;
    }

    protected virtual bool CanPoolParseSessions => _netFieldTypeRegistry is not null;

    /// <summary>
    /// Indicates whether <see cref="DecryptBuffer"/> and <see cref="Decompress"/> are thread-safe to prefetch one <see cref="ReplayChunkType.ReplayData"/> chunk ahead while the current chunk is parsed.
    /// </summary>
    protected virtual bool CanPrefetchReplayDataChunks => false;

    /// <summary>
    /// Creates an isolated <see cref="ReplayParseSession"/> for a single <see cref="ReadReplay(FArchive)"/> invocation.
    /// </summary>
    protected virtual ReplayParseSession CreateParseSession()
    {
        var (guidCache, fieldParser) = CreateSessionServices();
        return new ReplayParseSession(guidCache, fieldParser, rentPooledArrays: true);
    }

    private ReplayParseSession AcquireParseSession()
    {
        if (CanPoolParseSessions && _sessionPool.TryDequeue(out var pooledSession))
        {
            Interlocked.Decrement(ref _pooledSessionCount);
            return pooledSession;
        }

        return CreateParseSession();
    }

    private void ReleaseParseSession(ReplayParseSession session)
    {
        if (CanPoolParseSessions && Volatile.Read(ref _pooledSessionCount) < MaxPooledSessions)
        {
            session.ResetForReuse();
            if (Interlocked.Increment(ref _pooledSessionCount) <= MaxPooledSessions)
            {
                _sessionPool.Enqueue(session);
                return;
            }

            Interlocked.Decrement(ref _pooledSessionCount);
        }

        session.Complete();
    }

    /// <summary>
    /// Creates the default fallback <see cref="ReplayParseSession"/> used by direct test and subclass calls.
    /// </summary>
    protected virtual ReplayParseSession CreateDefaultSession()
    {
        var (guidCache, fieldParser) = CreateDefaultSessionServices();
        return new ReplayParseSession(guidCache, fieldParser);
    }

    protected (INetGuidCache NetGuidCache, INetFieldParser NetFieldParser) CreateSessionServices()
    {
        if (_netFieldTypeRegistry is not null)
        {
            var guidCache = new NetGuidCache();
            var fieldParser = new NetFieldParser(guidCache, _netFieldTypeRegistry);
            return (guidCache, fieldParser);
        }

        return (_fallbackGuidCache!, _fallbackFieldParser!);
    }

    protected (INetGuidCache NetGuidCache, INetFieldParser NetFieldParser) CreateDefaultSessionServices()
    {
        if (_fallbackGuidCache is not null && _fallbackFieldParser is not null)
        {
            return (_fallbackGuidCache, _fallbackFieldParser);
        }

        return CreateSessionServices();
    }

    /// <summary>
    /// Parses the entire replay.
    /// It first parses the info section, and then all chunks.
    /// </summary>
    public virtual T ReadReplay(FArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        var session = AcquireParseSession();

        try
        {
            ReadReplayInfo(archive, session);
            ReadReplayChunks(archive, session);

            return FinalizeReplay(session);
        }
        finally
        {
            ReleaseParseSession(session);
        }
    }

    /// <summary>
    /// Asynchronously reads and parses a replay from <paramref name="stream"/>.
    /// Uses a zero-copy in-memory path when <paramref name="stream"/> is a <see cref="MemoryStream"/> exposing its buffer,
    /// and otherwise streams one chunk at a time using pooled buffers.
    /// </summary>
    public virtual async Task<T> ReadReplayAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();

        if (stream is MemoryStream existingMemoryStream && existingMemoryStream.TryGetBuffer(out ArraySegment<byte> buffer))
        {
            var position = (int)existingMemoryStream.Position;
            if (position >= existingMemoryStream.Length)
            {
                using var emptyArchive = new BinaryReader(ReadOnlyMemory<byte>.Empty);
                return ReadReplay(emptyArchive);
            }

            using var memoryArchive = new BinaryReader(buffer.AsMemory(position, (int)(existingMemoryStream.Length - position)));
            return ReadReplay(memoryArchive);
        }

        var session = AcquireParseSession();

        try
        {
            var replayVersion = await ReadReplayInfoAsync(stream, session, cancellationToken).ConfigureAwait(false);
            await ReadReplayChunksAsync(stream, replayVersion, session, cancellationToken).ConfigureAwait(false);
            return FinalizeReplay(session);
        }
        finally
        {
            ReleaseParseSession(session);
        }
    }

    /// <summary>
    /// Synchronously reads and parses a replay from <paramref name="stream"/>.
    /// Uses a zero-copy in-memory path when <paramref name="stream"/> is a <see cref="MemoryStream"/> exposing its buffer,
    /// and otherwise streams one chunk at a time using pooled buffers without buffering skipped chunks such as checkpoints.
    /// </summary>
    protected internal T ReadReplayFromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream is MemoryStream existingMemoryStream && existingMemoryStream.TryGetBuffer(out ArraySegment<byte> buffer))
        {
            var position = (int)existingMemoryStream.Position;
            if (position >= existingMemoryStream.Length)
            {
                using var emptyArchive = new BinaryReader(ReadOnlyMemory<byte>.Empty);
                return ReadReplay(emptyArchive);
            }

            using var memoryArchive = new BinaryReader(buffer.AsMemory(position, (int)(existingMemoryStream.Length - position)));
            return ReadReplay(memoryArchive);
        }

        var session = AcquireParseSession();

        try
        {
            var replayVersion = ReadReplayInfoFromStream(stream, session);
            ReadReplayChunksFromStream(stream, replayVersion, session);
            return FinalizeReplay(session);
        }
        finally
        {
            ReleaseParseSession(session);
        }
    }

    /// <summary>
    /// Finalizes the parsed replay produced for <paramref name="session"/>.
    /// </summary>
    protected virtual T FinalizeReplay(ReplayParseSession session) => session.Replay;

    /// <summary>
    /// Reset the default session back to initial values.
    /// </summary>
    protected virtual void Cleanup() => DefaultSession.Reset();

#if DEBUG
    public virtual void Debug(string filename, string directory, ReadOnlySpan<byte> data)
    {
        if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes($"{directory}/{filename}.dump", data.ToArray());
    }

    public void Debug(string filename, string line)
    {
        if (IsDebugMode)
        {
            File.AppendAllLines($"{filename}.txt", new string[1] { line });
        }
    }
#endif

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L4892
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L282
    /// </summary>
    protected internal virtual void ReadCheckpoint(FArchive archive) => ReadCheckpoint(archive, DefaultSession);

    protected internal virtual void ReadCheckpoint(FArchive archive, ReplayParseSession session)
    {
        // TODO add support for bDeltaCheckpoint ??

        var info = new CheckpointInfo
        {
            Id = archive.ReadFString(),
            Group = archive.ReadFString(),
            Metadata = archive.ReadFString(),
            StartTime = archive.ReadUInt32(),
            EndTime = archive.ReadUInt32(),
            SizeInBytes = archive.ReadInt32()
        };

        using var decrypted = DecryptBuffer(archive, info.SizeInBytes, session);
        using var binaryArchive = Decompress(decrypted, session);

        // SerializeDeletedStartupActors
        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L1916

        if (binaryArchive.HasDeltaCheckpoints())
        {
            var checkPointSize = binaryArchive.ReadUInt32();
        }

        if (binaryArchive.HasLevelStreamingFixes())
        {
            var packetOffset = binaryArchive.ReadInt64();
        }

        if (binaryArchive.NetworkVersion >= NetworkVersionHistory.HISTORY_MULTIPLE_LEVELS)
        {
            var levelForCheckpoint = binaryArchive.ReadInt32();
        }

        if (binaryArchive.NetworkVersion >= NetworkVersionHistory.HISTORY_DELETED_STARTUP_ACTORS)
        {
            if (binaryArchive.HasDeltaCheckpoints())
            {
                throw new NotImplementedException("Delta checkpoints not supported currently");
            }

            var deletedNetStartupActors = binaryArchive.ReadArray(binaryArchive.ReadFString);
        }

        // SerializeGuidCache
        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L1591
        var count = binaryArchive.ReadInt32();
        for (var i = 0; i < count; i++)
        {
            var guid = binaryArchive.ReadIntPacked();

            var outerGuid = new NetworkGUID
            {
                Value = binaryArchive.ReadIntPacked()
            };
            var pathName = string.Empty;

            if (binaryArchive.NetworkVersion < NetworkVersionHistory.HISTORY_GUID_NAMETABLE)
            {
                pathName = binaryArchive.ReadFString();
            }
            else
            {
                var isExported = binaryArchive.ReadBoolean();

                if (isExported)
                {
                    pathName = binaryArchive.ReadFString();
                }
                else
                {
                    var pathNameIndex = binaryArchive.ReadIntPacked();
                }
            }

            uint networkChecksum = 0;
            if (binaryArchive.NetworkVersion < NetworkVersionHistory.HISTORY_GUIDCACHE_CHECKSUMS)
            {
                networkChecksum = binaryArchive.ReadUInt32();
            }

            var flags = binaryArchive.ReadByte();
            var cacheObject = new NetGuidCacheObject
            {
                OuterGuid = outerGuid,
                PathName = pathName,
                NetworkChecksum = networkChecksum,
                Flags = flags
            };

            // DemoNetDriver 5319
            // GuidCache->ObjectLookup.Add(Guid, CacheObject);
        }

        if (binaryArchive.HasDeltaCheckpoints())
        {
            throw new NotImplementedException("Delta checkpoints not implemented");
        }
        else
        {
            // Clear all of our mappings, since we're starting over
            session.NetGuidCache.ClearExportGroups();

            // SerializeNetFieldExportGroupMap
            // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1289
            var numNetFieldExportGroups = binaryArchive.ReadUInt32();
            for (var i = 0; i < numNetFieldExportGroups; i++)
            {
                var group = ReadNetFieldExportGroupMap(binaryArchive);

                // Add the export group to the map
                session.NetGuidCache.AddToExportGroupMap(group.PathName, group);
            }
        }

        //Remove all actors
        foreach (var channel in session.Channels)
        {
            if (channel == null)
            {
                continue;
            }

            channel.Actor = null;
        }

        // SerializeDemoFrameFromQueuedDemoPackets
        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L1978
        ReadDemoFrameIntoPlaybackPackets(binaryArchive, session);
        session.CheckpointIndex++;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L363
    /// </summary>
    protected internal virtual void ReadEvent(FArchive archive) => ReadEvent(archive, DefaultSession);

    protected internal virtual void ReadEvent(FArchive archive, ReplayParseSession session)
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

        throw new UnknownEventException($"Unknown event with id {info.Id}, group {info.Group}, metadata {info.Metadata}, size {info.SizeInBytes}");
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L243
    /// </summary>
    protected internal virtual void ReadReplayChunks(FArchive archive) => ReadReplayChunks(archive, DefaultSession);

    protected internal virtual void ReadReplayChunks(FArchive archive, ReplayParseSession session)
    {
        while (!archive.AtEnd())
        {
            var chunkType = archive.ReadUInt32AsEnum<ReplayChunkType>();
            var chunkSize = archive.ReadInt32();
            var offset = archive.Position;

            if (chunkSize <= 0 || (long)chunkSize + offset > int.MaxValue)
            {
                _logger?.LogError("Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}. Stopping the parsing...", chunkSize, chunkType, archive.Position);
                archive.SetError();
                return;
            }

            if (chunkType == ReplayChunkType.ReplayData && _parseMode > ParseMode.EventsOnly)
            {
                ReadReplayData(archive, chunkSize, session);
            }

            else if (chunkType == ReplayChunkType.Checkpoint)
            {
                // Checkpoints are used for fast forwarding,
                // we dont need it unless we want to process small parts of replay files.
                //ReadCheckpoint(archive, session);
            }

            else if (chunkType == ReplayChunkType.Event)
            {
                ReadEvent(archive, session);
            }

            else if (chunkType == ReplayChunkType.Header)
            {
                ReadReplayHeader(archive, session);
            }

            if (archive.Position != offset + chunkSize)
            {
                _logger?.LogDebug("Chunk ({chunkType}) at offset {offset} not fully read...", chunkType, offset);
                archive.Seek(offset + chunkSize, SeekOrigin.Begin);
            }
        }
    }

    /// <summary>
    /// Streams and parses replay chunks one chunk at a time from <paramref name="stream"/> using pooled chunk buffers.
    /// </summary>
    protected internal virtual async Task ReadReplayChunksAsync(
        Stream stream,
        ReplayVersionHistory replayVersion,
        ReplayParseSession session,
        CancellationToken cancellationToken = default)
    {
        var headerBuffer = ArrayPool<byte>.Shared.Rent(8);
        byte[]? chunkBuffer = null;
        try
        {
            NetworkReplayVersion? networkReplayVersion = null;
            long offset = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var bytesRead = await stream.ReadAtLeastAsync(
                    headerBuffer.AsMemory(0, 8),
                    minimumBytes: 8,
                    throwOnEndOfStream: false,
                    cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                if (bytesRead < 8)
                {
                    throw new EndOfStreamException($"Truncated replay chunk header at offset {offset}: expected 8 bytes, read {bytesRead} bytes.");
                }

                var chunkType = (ReplayChunkType)BinaryPrimitives.ReadUInt32LittleEndian(headerBuffer.AsSpan(0, 4));
                var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(headerBuffer.AsSpan(4, 4));
                offset += 8;

                if (chunkSize <= 0)
                {
                    _logger?.LogError("Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}. Stopping the parsing...", chunkSize, chunkType, offset);
                    throw new InvalidReplayException($"Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}.");
                }

                if (stream.CanSeek && chunkSize > stream.Length - stream.Position)
                {
                    throw new EndOfStreamException($"Truncated replay chunk ({chunkType}) at offset {offset}: expected {chunkSize} bytes, remaining {stream.Length - stream.Position} bytes.");
                }

                var shouldParse =
                    (chunkType == ReplayChunkType.ReplayData && _parseMode > ParseMode.EventsOnly) ||
                    chunkType == ReplayChunkType.Event ||
                    chunkType == ReplayChunkType.Header;

                if (!shouldParse)
                {
                    await SkipBytesAsync(stream, chunkSize, cancellationToken).ConfigureAwait(false);
                    offset += chunkSize;
                    continue;
                }

                // When a ReplayData chunk is neither compressed nor encrypted, ReadExternalData can retain a slice
                // of the chunk archive in NetGuidCache.ExternalData across chunks, so use an owned buffer in that case.
                var requiresOwnedBuffer =
                    chunkType == ReplayChunkType.ReplayData &&
                    !session.Replay.Info.IsCompressed &&
                    !session.Replay.Info.IsEncrypted;

                if (requiresOwnedBuffer)
                {
                    var ownedBuffer = new byte[chunkSize];
                    await stream.ReadExactlyAsync(ownedBuffer, cancellationToken).ConfigureAwait(false);
                    networkReplayVersion = ProcessReplayChunk(ownedBuffer, chunkType, chunkSize, offset, replayVersion, networkReplayVersion, session);
                }
                else
                {
                    if (chunkBuffer is null || chunkBuffer.Length < chunkSize)
                    {
                        if (chunkBuffer is not null)
                        {
                            ArrayPool<byte>.Shared.Return(chunkBuffer);
                        }

                        chunkBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
                    }

                    var chunkMemory = chunkBuffer.AsMemory(0, chunkSize);
                    await stream.ReadExactlyAsync(chunkMemory, cancellationToken).ConfigureAwait(false);
                    networkReplayVersion = ProcessReplayChunk(chunkMemory, chunkType, chunkSize, offset, replayVersion, networkReplayVersion, session);
                }

                offset += chunkSize;
            }
        }
        finally
        {
            if (chunkBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(chunkBuffer);
            }

            ArrayPool<byte>.Shared.Return(headerBuffer);
        }
    }

    private void ReadReplayChunksFromStream(
        Stream stream,
        ReplayVersionHistory replayVersion,
        ReplayParseSession session)
    {
        Span<byte> headerBuffer = stackalloc byte[8];
        byte[]? chunkBuffer = null;
        try
        {
            NetworkReplayVersion? networkReplayVersion = null;
            long offset = 0;

            while (true)
            {
                var bytesRead = stream.ReadAtLeast(headerBuffer, minimumBytes: 8, throwOnEndOfStream: false);
                if (bytesRead == 0)
                {
                    break;
                }

                if (bytesRead < 8)
                {
                    throw new EndOfStreamException($"Truncated replay chunk header at offset {offset}: expected 8 bytes, read {bytesRead} bytes.");
                }

                var chunkType = (ReplayChunkType)BinaryPrimitives.ReadUInt32LittleEndian(headerBuffer[..4]);
                var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(headerBuffer.Slice(4, 4));
                offset += 8;

                if (chunkSize <= 0)
                {
                    _logger?.LogError("Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}. Stopping the parsing...", chunkSize, chunkType, offset);
                    throw new InvalidReplayException($"Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}.");
                }

                if (stream.CanSeek && chunkSize > stream.Length - stream.Position)
                {
                    throw new EndOfStreamException($"Truncated replay chunk ({chunkType}) at offset {offset}: expected {chunkSize} bytes, remaining {stream.Length - stream.Position} bytes.");
                }

                var shouldParse =
                    (chunkType == ReplayChunkType.ReplayData && _parseMode > ParseMode.EventsOnly) ||
                    chunkType == ReplayChunkType.Event ||
                    chunkType == ReplayChunkType.Header;

                if (!shouldParse)
                {
                    SkipBytesFromStream(stream, chunkSize);
                    offset += chunkSize;
                    continue;
                }

                var requiresOwnedBuffer =
                    chunkType == ReplayChunkType.ReplayData &&
                    !session.Replay.Info.IsCompressed &&
                    !session.Replay.Info.IsEncrypted;

                if (requiresOwnedBuffer)
                {
                    var ownedBuffer = new byte[chunkSize];
                    stream.ReadExactly(ownedBuffer);
                    networkReplayVersion = ProcessReplayChunk(ownedBuffer, chunkType, chunkSize, offset, replayVersion, networkReplayVersion, session);
                }
                else
                {
                    if (chunkBuffer is null || chunkBuffer.Length < chunkSize)
                    {
                        if (chunkBuffer is not null)
                        {
                            ArrayPool<byte>.Shared.Return(chunkBuffer);
                        }

                        chunkBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
                    }

                    stream.ReadExactly(chunkBuffer.AsSpan(0, chunkSize));
                    if (chunkType == ReplayChunkType.ReplayData
                        && CanPrefetchReplayDataChunks
                        && (session.Replay.Info.IsCompressed || session.Replay.Info.IsEncrypted))
                    {
                        using var preparedFirst = PrepareReplayDataArchive(
                            chunkBuffer.AsMemory(0, chunkSize),
                            chunkSize,
                            replayVersion,
                            networkReplayVersion,
                            session);
                        ReadPrefetchedReplayChunksFromStream(
                            stream,
                            replayVersion,
                            networkReplayVersion,
                            offset + chunkSize,
                            preparedFirst,
                            session);
                        break;
                    }

                    networkReplayVersion = ProcessReplayChunk(chunkBuffer.AsMemory(0, chunkSize), chunkType, chunkSize, offset, replayVersion, networkReplayVersion, session);
                }

                offset += chunkSize;
            }
        }
        finally
        {
            if (chunkBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(chunkBuffer);
            }
        }
    }

    private FArchive PrepareReplayDataArchive(
        ReadOnlyMemory<byte> chunkMemory,
        int fallbackChunkSize,
        ReplayVersionHistory replayVersion,
        NetworkReplayVersion? networkReplayVersion,
        ReplayParseSession session)
    {
        using var archive = new BinaryReader(chunkMemory)
        {
            ReplayVersion = replayVersion,
            EngineNetworkVersion = session.Replay.Header.EngineNetworkVersion,
            NetworkVersion = session.Replay.Header.NetworkVersion,
            ReplayHeaderFlags = session.Replay.Header.Flags,
            NetworkReplayVersion = networkReplayVersion
        };

        ReplayDataInfo info;
        if (archive.ReplayVersion.HasFlag(ReplayVersionHistory.HISTORY_STREAM_CHUNK_TIMES))
        {
            info = new ReplayDataInfo(
                Start: archive.ReadUInt32(),
                End: archive.ReadUInt32(),
                Length: (int)archive.ReadUInt32());
        }
        else
        {
            info = new ReplayDataInfo(0, 0, fallbackChunkSize);
        }

        if (archive.ReplayVersion.HasFlag(ReplayVersionHistory.HISTORY_ENCRYPTION))
        {
            archive.ReadInt32();
        }

        using var decrypted = DecryptBuffer(archive, info.Length, session);
        var binaryArchive = Decompress(decrypted, session);
        binaryArchive.NetworkReplayVersion = networkReplayVersion;
        return binaryArchive;
    }

    private readonly struct PrefetchedChunk
    {
        public readonly bool IsEof;
        public readonly ReplayChunkType ChunkType;
        public readonly int ChunkSize;
        public readonly long ChunkOffset;
        public readonly long NextOffset;
        public readonly FArchive? PreparedArchive;
        public readonly byte[]? RawPooledBuffer;

        private PrefetchedChunk(
            bool isEof,
            ReplayChunkType chunkType,
            int chunkSize,
            long chunkOffset,
            long nextOffset,
            FArchive? preparedArchive,
            byte[]? rawPooledBuffer)
        {
            IsEof = isEof;
            ChunkType = chunkType;
            ChunkSize = chunkSize;
            ChunkOffset = chunkOffset;
            NextOffset = nextOffset;
            PreparedArchive = preparedArchive;
            RawPooledBuffer = rawPooledBuffer;
        }

        public static PrefetchedChunk Eof => new(true, default, 0, 0, 0, null, null);

        public static PrefetchedChunk ForReplayData(long nextOffset, FArchive preparedArchive) =>
            new(false, ReplayChunkType.ReplayData, 0, 0, nextOffset, preparedArchive, null);

        public static PrefetchedChunk ForRaw(ReplayChunkType chunkType, int chunkSize, long chunkOffset, long nextOffset, byte[] rawPooledBuffer) =>
            new(false, chunkType, chunkSize, chunkOffset, nextOffset, null, rawPooledBuffer);

        public void Dispose()
        {
            PreparedArchive?.Dispose();
            if (RawPooledBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(RawPooledBuffer);
            }
        }
    }

    private PrefetchedChunk PrefetchNextChunk(
        Stream stream,
        ReplayVersionHistory replayVersion,
        NetworkReplayVersion? networkReplayVersion,
        ReplayParseSession session,
        long offset)
    {
        Span<byte> headerBuffer = stackalloc byte[8];
        while (true)
        {
            var bytesRead = stream.ReadAtLeast(headerBuffer, minimumBytes: 8, throwOnEndOfStream: false);
            if (bytesRead == 0)
            {
                return PrefetchedChunk.Eof;
            }

            if (bytesRead < 8)
            {
                throw new EndOfStreamException($"Truncated replay chunk header at offset {offset}: expected 8 bytes, read {bytesRead} bytes.");
            }

            var chunkType = (ReplayChunkType)BinaryPrimitives.ReadUInt32LittleEndian(headerBuffer[..4]);
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(headerBuffer.Slice(4, 4));
            offset += 8;

            if (chunkSize <= 0)
            {
                _logger?.LogError("Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}. Stopping the parsing...", chunkSize, chunkType, offset);
                throw new InvalidReplayException($"Invalid chunk size ({chunkSize} for chunk {chunkType}) at offset {offset}.");
            }

            if (stream.CanSeek && chunkSize > stream.Length - stream.Position)
            {
                throw new EndOfStreamException($"Truncated replay chunk ({chunkType}) at offset {offset}: expected {chunkSize} bytes, remaining {stream.Length - stream.Position} bytes.");
            }

            var shouldParse =
                (chunkType == ReplayChunkType.ReplayData && _parseMode > ParseMode.EventsOnly) ||
                chunkType == ReplayChunkType.Event ||
                chunkType == ReplayChunkType.Header;

            if (!shouldParse)
            {
                SkipBytesFromStream(stream, chunkSize);
                offset += chunkSize;
                continue;
            }

            var rawBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
            try
            {
                stream.ReadExactly(rawBuffer.AsSpan(0, chunkSize));
                if (chunkType == ReplayChunkType.ReplayData)
                {
                    var prepared = PrepareReplayDataArchive(
                        rawBuffer.AsMemory(0, chunkSize),
                        chunkSize,
                        replayVersion,
                        networkReplayVersion,
                        session);
                    ArrayPool<byte>.Shared.Return(rawBuffer);
                    rawBuffer = null;
                    return PrefetchedChunk.ForReplayData(offset + chunkSize, prepared);
                }

                var rawResult = PrefetchedChunk.ForRaw(chunkType, chunkSize, offset, offset + chunkSize, rawBuffer);
                rawBuffer = null;
                return rawResult;
            }
            finally
            {
                if (rawBuffer is not null)
                {
                    ArrayPool<byte>.Shared.Return(rawBuffer);
                }
            }
        }
    }

    private void ReadPrefetchedReplayChunksFromStream(
        Stream stream,
        ReplayVersionHistory replayVersion,
        NetworkReplayVersion? networkReplayVersion,
        long nextOffset,
        FArchive firstReplayDataArchive,
        ReplayParseSession session)
    {
        var currentArchive = firstReplayDataArchive;
        Task<PrefetchedChunk>? prefetchTask = Task.Run(
            () => PrefetchNextChunk(stream, replayVersion, networkReplayVersion, session, nextOffset));

        try
        {
            while (!currentArchive.AtEnd())
            {
                ReadDemoFrameIntoPlaybackPackets(currentArchive, session);
            }

            session.ReplayDataIndex++;

            while (prefetchTask is not null)
            {
                var next = prefetchTask.GetAwaiter().GetResult();
                prefetchTask = null;

                if (next.IsEof)
                {
                    break;
                }

                if (next.PreparedArchive is { } prepared)
                {
                    var upcomingOffset = next.NextOffset;
                    prefetchTask = Task.Run(
                        () => PrefetchNextChunk(stream, replayVersion, networkReplayVersion, session, upcomingOffset));

                    using (prepared)
                    {
                        prepared.NetworkReplayVersion = networkReplayVersion;
                        while (!prepared.AtEnd())
                        {
                            ReadDemoFrameIntoPlaybackPackets(prepared, session);
                        }

                        session.ReplayDataIndex++;
                    }
                }
                else
                {
                    var rawBuffer = next.RawPooledBuffer!;
                    try
                    {
                        networkReplayVersion = ProcessReplayChunk(
                            rawBuffer.AsMemory(0, next.ChunkSize),
                            next.ChunkType,
                            next.ChunkSize,
                            next.ChunkOffset,
                            replayVersion,
                            networkReplayVersion,
                            session);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rawBuffer);
                    }

                    var upcomingOffset = next.NextOffset;
                    prefetchTask = Task.Run(
                        () => PrefetchNextChunk(stream, replayVersion, networkReplayVersion, session, upcomingOffset));
                }
            }
        }
        finally
        {
            if (prefetchTask is not null)
            {
                try
                {
                    prefetchTask.GetAwaiter().GetResult().Dispose();
                }
                catch
                {
                }
            }
        }
    }

    private NetworkReplayVersion? ProcessReplayChunk(
        ReadOnlyMemory<byte> chunkMemory,
        ReplayChunkType chunkType,
        int chunkSize,
        long offset,
        ReplayVersionHistory replayVersion,
        NetworkReplayVersion? networkReplayVersion,
        ReplayParseSession session)
    {
        using var chunkArchive = new BinaryReader(chunkMemory)
        {
            ReplayVersion = replayVersion,
            EngineNetworkVersion = session.Replay.Header.EngineNetworkVersion,
            NetworkVersion = session.Replay.Header.NetworkVersion,
            ReplayHeaderFlags = session.Replay.Header.Flags,
            NetworkReplayVersion = networkReplayVersion
        };

        if (chunkType == ReplayChunkType.ReplayData)
        {
            ReadReplayData(chunkArchive, chunkSize, session);
        }
        else if (chunkType == ReplayChunkType.Event)
        {
            ReadEvent(chunkArchive, session);
        }
        else if (chunkType == ReplayChunkType.Header)
        {
            ReadReplayHeader(chunkArchive, session);
            networkReplayVersion = chunkArchive.NetworkReplayVersion;
        }

        if (chunkArchive.Position != chunkSize)
        {
            _logger?.LogDebug("Chunk ({chunkType}) at offset {offset} not fully read...", chunkType, offset);
        }

        return networkReplayVersion;
    }


    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L318
    /// </summary>
    protected internal virtual void ReadReplayData(FArchive archive, int fallbackChunkSize) => ReadReplayData(archive, fallbackChunkSize, DefaultSession);

    protected internal virtual void ReadReplayData(FArchive archive, int fallbackChunkSize, ReplayParseSession session)
    {
        ReplayDataInfo info;
        if (archive.ReplayVersion.HasFlag(ReplayVersionHistory.HISTORY_STREAM_CHUNK_TIMES))
        {
            info = new ReplayDataInfo(
                Start: archive.ReadUInt32(),
                End: archive.ReadUInt32(),
                Length: (int)archive.ReadUInt32());
        }
        else
        {
            info = new ReplayDataInfo(0, 0, fallbackChunkSize);
        }

        if (archive.ReplayVersion.HasFlag(ReplayVersionHistory.HISTORY_ENCRYPTION))
        {
            // memorySizeInBytes
            archive.ReadInt32();
        }

        using var decrypted = DecryptBuffer(archive, info.Length, session);
        using var binaryArchive = Decompress(decrypted, session);
        while (!binaryArchive.AtEnd())
        {
            ReadDemoFrameIntoPlaybackPackets(binaryArchive, session);
        }
        session.ReplayDataIndex++;
    }

    /// <summary>
    /// Parse the replay header and set it to the <see cref="Replay"/>.
    /// see https://github.com/EpicGames/UnrealEngine/blob/811c1ce579564fa92ecc22d9b70cbe9c8a8e4b9a/Engine/Source/Runtime/Engine/Classes/Engine/DemoNetDriver.h#L191
    /// </summary>
    protected internal virtual void ReadReplayHeader(FArchive archive) => ReadReplayHeader(archive, DefaultSession);

    protected internal virtual void ReadReplayHeader(FArchive archive, ReplayParseSession session)
    {
        var magic = archive.ReadUInt32();

        if (magic != NetworkMagic)
        {
            _logger?.LogError("Header.Magic != NETWORK_DEMO_MAGIC. Header.Magic: {magic}, NETWORK_DEMO_MAGIC: {NetworkMagic}", magic, NetworkMagic);
            throw new InvalidReplayException($"Header.Magic != NETWORK_DEMO_MAGIC. Header.Magic: {magic}, NETWORK_DEMO_MAGIC: {NetworkMagic}");
        }

        var networkVersion = archive.ReadUInt32AsEnum<NetworkVersionHistory>();

        if (networkVersion > NetworkVersionHistory.LATEST)
        {
            _logger?.LogWarning("Found unexpected NetworkVersionHistory: {NetworkVersion}", networkVersion);
        }

        if (networkVersion <= NetworkVersionHistory.HISTORY_EXTRA_VERSION)
        {
            _logger?.LogError("Header.Version < MIN_NETWORK_DEMO_VERSION. Header.Version: {NetworkVersion}, MIN_NETWORK_DEMO_VERSION: {MinVersion}", networkVersion, NetworkVersionHistory.HISTORY_EXTRA_VERSION);
            throw new InvalidReplayException($"Header.Version < MIN_NETWORK_DEMO_VERSION. Header.Version: {networkVersion}, MIN_NETWORK_DEMO_VERSION: {NetworkVersionHistory.HISTORY_EXTRA_VERSION}");
        }

        if (networkVersion >= NetworkVersionHistory.HISTORY_USE_CUSTOM_VERSION)
        {
            var customVersionCount = archive.ReadInt32();

            //var fguid = archive.ReadGUID();
            //var latestVersion = archive.ReadInt32();
            archive.SkipBytes(customVersionCount * 20);
        }

        var networkChecksum = archive.ReadUInt32();
        var engineNetworkVersion = archive.ReadUInt32AsEnum<EngineNetworkVersionHistory>();

        if (engineNetworkVersion > EngineNetworkVersionHistory.LATEST)
        {
            _logger?.LogWarning("Found unexpected EngineNetworkVersionHistory: {EngineNetworkVersion}", engineNetworkVersion);
        }

        var gameNetworkProtocolVersion = archive.ReadUInt32();
        var guid = string.Empty;

        if (networkVersion >= NetworkVersionHistory.HISTORY_HEADER_GUID)
        {
            guid = archive.ReadGUID();
        }

        ushort major = 0;
        ushort minor = 0;
        ushort patch = 0;
        uint changelist;
        var branch = string.Empty;

        if (networkVersion >= NetworkVersionHistory.HISTORY_SAVE_FULL_ENGINE_VERSION)
        {
            major = archive.ReadUInt16();
            minor = archive.ReadUInt16();
            patch = archive.ReadUInt16();
            changelist = archive.ReadUInt32();
            branch = archive.ReadFString();

            archive.NetworkReplayVersion = new NetworkReplayVersion()
            {
                Major = major,
                Minor = minor,
                Patch = patch,
                Changelist = changelist,
                Branch = branch
            };
        }
        else
        {
            changelist = archive.ReadUInt32();
        }

        uint ue4Version = 0;
        uint ue5Version = 0;
        uint packageVersionLicenseeUe = 0;
        if (networkVersion >= NetworkVersionHistory.HISTORY_RECORDING_METADATA)
        {
            ue4Version = archive.ReadUInt32();
            ue5Version = archive.ReadUInt32();
            packageVersionLicenseeUe = archive.ReadUInt32();
        }

        if (networkVersion <= NetworkVersionHistory.HISTORY_MULTIPLE_LEVELS)
        {
            throw new NotImplementedException("HISTORY_MULTIPLE_LEVELS not supported yet.");
        }

        var levelNamesAndTimes = archive.ReadTupleArray(archive.ReadFString, archive.ReadUInt32);
        ReplayHeaderFlags flags = default;

        if (networkVersion >= NetworkVersionHistory.HISTORY_HEADER_FLAGS)
        {
            flags = archive.ReadUInt32AsEnum<ReplayHeaderFlags>();
            archive.ReplayHeaderFlags = flags;
        }

        var gameSpecificData = archive.ReadArray(archive.ReadFString);
        string? platform = null;
        BuildTargetType? buildTargetType = null;

        if (networkVersion >= NetworkVersionHistory.HISTORY_SAVE_PACKAGE_VERSION_UE)
        {
            _ = archive.ReadSingle();
            _ = archive.ReadSingle();
            _ = archive.ReadSingle();
            _ = archive.ReadSingle();

            platform = archive.ReadFString();
            _ = archive.ReadByte();
            buildTargetType = archive.ReadByteAsEnum<BuildTargetType>();
        }

        var header = new ReplayHeader
        {
            NetworkVersion = networkVersion,
            NetworkChecksum = networkChecksum,
            EngineNetworkVersion = engineNetworkVersion,
            GameNetworkProtocolVersion = gameNetworkProtocolVersion,
            Guid = guid,
            Major = major,
            Minor = minor,
            Patch = patch,
            Changelist = changelist,
            Branch = branch,
            UE4Version = ue4Version,
            UE5Version = ue5Version,
            PackageVersionLicenseeUE = packageVersionLicenseeUe,
            LevelNamesAndTimes = levelNamesAndTimes,
            Flags = flags,
            GameSpecificData = gameSpecificData,
            Platform = platform,
            BuildTargetType = buildTargetType
        };

        archive.EngineNetworkVersion = header.EngineNetworkVersion;
        archive.NetworkVersion = header.NetworkVersion;

        session.Replay.Header = header;

        session.PacketReader.EngineNetworkVersion = header.EngineNetworkVersion;
        session.PacketReader.NetworkVersion = header.NetworkVersion;
        session.PacketReader.ReplayHeaderFlags = header.Flags;
        session.PacketReader.NetworkReplayVersion = archive.NetworkReplayVersion;

        session.ExportReader.EngineNetworkVersion = header.EngineNetworkVersion;
        session.ExportReader.NetworkVersion = header.NetworkVersion;
        session.ExportReader.ReplayHeaderFlags = header.Flags;
        session.ExportReader.NetworkReplayVersion = archive.NetworkReplayVersion;

        session.CmdReader.EngineNetworkVersion = header.EngineNetworkVersion;
        session.CmdReader.NetworkVersion = header.NetworkVersion;
        session.CmdReader.ReplayHeaderFlags = header.Flags;
        session.CmdReader.NetworkReplayVersion = archive.NetworkReplayVersion;
    }


    /// <summary>
    /// Parse the replay info and set it on the <see cref="Replay"/>.
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Private/LocalFileNetworkReplayStreaming.cpp#L183
    /// </summary>
    protected internal virtual void ReadReplayInfo(FArchive archive) => ReadReplayInfo(archive, DefaultSession);

    protected internal virtual void ReadReplayInfo(FArchive archive, ReplayParseSession session)
    {
        var magicNumber = archive.ReadUInt32();

        if (magicNumber != FileMagic)
        {
            _logger?.LogError("Invalid replay file, expected file magic {ExpectedMagic}, found {ActualMagic}", FileMagic, magicNumber);
            throw new InvalidReplayException("Invalid replay file");
        }

        var fileVersion = archive.ReadUInt32AsEnum<ReplayVersionHistory>();
        archive.ReplayVersion = fileVersion;

        if (fileVersion > ReplayVersionHistory.LATEST)
        {
            _logger?.LogWarning("Found unexpected ReplayVersionHistory: {FileVersion}", fileVersion);
        }
        if (archive.ReplayVersion >= ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS)
        {
            var customVersionCount = archive.ReadInt32();

            // version guid -> 16 bytes
            // version -> 4 bytes
            archive.SkipBytes(customVersionCount * 20);
        }
        var lengthInMs = archive.ReadUInt32();
        var networkVersion = archive.ReadUInt32();
        var changelist = archive.ReadUInt32();
        var friendlyName = archive.ReadFString();
        var isLive = archive.ReadUInt32AsBoolean();
        DateTime timestamp = default;
        bool isCompressed = false;
        bool isEncrypted = false;
        ReadOnlyMemory<byte> encryptionKey = default;

        if (fileVersion >= ReplayVersionHistory.HISTORY_RECORDED_TIMESTAMP)
        {
            timestamp = DateTime.FromBinary(archive.ReadInt64());
        }

        if (fileVersion >= ReplayVersionHistory.HISTORY_COMPRESSION)
        {
            isCompressed = archive.ReadUInt32AsBoolean();
        }

        if (fileVersion >= ReplayVersionHistory.HISTORY_ENCRYPTION)
        {
            isEncrypted = archive.ReadUInt32AsBoolean();
            var size = archive.ReadUInt32();
            encryptionKey = archive.ReadBytes(size).ToArray();
        }

        var info = new ReplayInfo
        {
            FileVersion = fileVersion,
            LengthInMs = lengthInMs,
            NetworkVersion = networkVersion,
            Changelist = changelist,
            FriendlyName = friendlyName,
            IsLive = isLive,
            Timestamp = timestamp,
            IsCompressed = isCompressed,
            IsEncrypted = isEncrypted,
            EncryptionKey = encryptionKey
        };

        if (!info.IsLive && info.IsEncrypted && (info.EncryptionKey.Length == 0))
        {
            _logger?.LogError("ReadReplayInfo: Completed replay is marked encrypted but has no key!");
            throw new InvalidReplayException("Completed replay is marked encrypted but has no key!");
        }

        if (info.IsLive && info.IsEncrypted)
        {
            _logger?.LogError("ReadReplayInfo: Replay is marked encrypted but not yet marked as completed!");
            throw new InvalidReplayException("Replay is marked encrypted but not yet marked as completed!");
        }

        session.Replay.Info = info;
    }

    /// <summary>
    /// Asynchronously reads and validates the <see cref="ReplayInfo"/> header directly from <paramref name="stream"/>.
    /// </summary>
    protected internal virtual async Task<ReplayVersionHistory> ReadReplayInfoAsync(
        Stream stream,
        ReplayParseSession session,
        CancellationToken cancellationToken = default)
    {
        var scratch = ArrayPool<byte>.Shared.Rent(8);
        try
        {
            var magicNumber = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
            if (magicNumber != FileMagic)
            {
                _logger?.LogError("Invalid replay file, expected file magic {ExpectedMagic}, found {ActualMagic}", FileMagic, magicNumber);
                throw new InvalidReplayException("Invalid replay file");
            }

            var fileVersion = (ReplayVersionHistory)await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
            if (fileVersion > ReplayVersionHistory.LATEST)
            {
                _logger?.LogWarning("Found unexpected ReplayVersionHistory: {FileVersion}", fileVersion);
            }

            if (fileVersion >= ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS)
            {
                var customVersionCount = await ReadInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
                if (customVersionCount < 0)
                {
                    throw new InvalidReplayException($"Invalid custom version count: {customVersionCount}");
                }

                // version guid -> 16 bytes, version -> 4 bytes
                await SkipBytesAsync(stream, (long)customVersionCount * 20, cancellationToken).ConfigureAwait(false);
            }

            var lengthInMs = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
            var networkVersion = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
            var changelist = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
            var friendlyName = await ReadFStringAsync(stream, scratch, cancellationToken).ConfigureAwait(false);
            var isLive = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false) >= 1u;
            DateTime timestamp = default;
            var isCompressed = false;
            var isEncrypted = false;
            ReadOnlyMemory<byte> encryptionKey = default;

            if (fileVersion >= ReplayVersionHistory.HISTORY_RECORDED_TIMESTAMP)
            {
                timestamp = DateTime.FromBinary(await ReadInt64Async(stream, scratch, cancellationToken).ConfigureAwait(false));
            }

            if (fileVersion >= ReplayVersionHistory.HISTORY_COMPRESSION)
            {
                isCompressed = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false) >= 1u;
            }

            if (fileVersion >= ReplayVersionHistory.HISTORY_ENCRYPTION)
            {
                isEncrypted = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false) >= 1u;
                var size = await ReadUInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
                if (size > int.MaxValue)
                {
                    throw new InvalidReplayException($"Invalid encryption key length: {size}");
                }

                if (size > 0)
                {
                    if (stream.CanSeek && size > stream.Length - stream.Position)
                    {
                        throw new EndOfStreamException($"Truncated encryption key: expected {size} bytes, remaining {stream.Length - stream.Position} bytes.");
                    }

                    var keyBuffer = new byte[(int)size];
                    await stream.ReadExactlyAsync(keyBuffer, cancellationToken).ConfigureAwait(false);
                    encryptionKey = keyBuffer;
                }
                else
                {
                    encryptionKey = Array.Empty<byte>();
                }
            }

            var info = new ReplayInfo
            {
                FileVersion = fileVersion,
                LengthInMs = lengthInMs,
                NetworkVersion = networkVersion,
                Changelist = changelist,
                FriendlyName = friendlyName,
                IsLive = isLive,
                Timestamp = timestamp,
                IsCompressed = isCompressed,
                IsEncrypted = isEncrypted,
                EncryptionKey = encryptionKey
            };

            if (!info.IsLive && info.IsEncrypted && info.EncryptionKey.Length == 0)
            {
                _logger?.LogError("ReadReplayInfo: Completed replay is marked encrypted but has no key!");
                throw new InvalidReplayException("Completed replay is marked encrypted but has no key!");
            }

            if (info.IsLive && info.IsEncrypted)
            {
                _logger?.LogError("ReadReplayInfo: Replay is marked encrypted but not yet marked as completed!");
                throw new InvalidReplayException("Replay is marked encrypted but not yet marked as completed!");
            }

            session.Replay.Info = info;
            return fileVersion;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    private static async Task<uint> ReadUInt32Async(Stream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(scratch.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32LittleEndian(scratch.AsSpan(0, 4));
    }

    private static async Task<int> ReadInt32Async(Stream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(scratch.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32LittleEndian(scratch.AsSpan(0, 4));
    }

    private static async Task<long> ReadInt64Async(Stream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(scratch.AsMemory(0, 8), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt64LittleEndian(scratch.AsSpan(0, 8));
    }

    private static async Task<string> ReadFStringAsync(Stream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        var length = await ReadInt32Async(stream, scratch, cancellationToken).ConfigureAwait(false);
        if (length == 0)
        {
            return string.Empty;
        }

        var isUnicode = length < 0;
        var byteCountLong = isUnicode ? -2L * length : length;
        if (byteCountLong <= 0 || byteCountLong > int.MaxValue)
        {
            throw new InvalidReplayException($"Invalid FString length: {length}");
        }

        var byteCount = (int)byteCountLong;
        if (stream.CanSeek && byteCount > stream.Length - stream.Position)
        {
            throw new EndOfStreamException($"Truncated FString: expected {byteCount} bytes, remaining {stream.Length - stream.Position} bytes.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            return await ReadFStringAsyncDecode(buffer, byteCount, isUnicode, stream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private ReplayVersionHistory ReadReplayInfoFromStream(Stream stream, ReplayParseSession session)
    {
        Span<byte> scratch = stackalloc byte[8];
        var magicNumber = ReadUInt32FromStream(stream, scratch);
        if (magicNumber != FileMagic)
        {
            _logger?.LogError("Invalid replay file, expected file magic {ExpectedMagic}, found {ActualMagic}", FileMagic, magicNumber);
            throw new InvalidReplayException("Invalid replay file");
        }

        var fileVersion = (ReplayVersionHistory)ReadUInt32FromStream(stream, scratch);
        if (fileVersion > ReplayVersionHistory.LATEST)
        {
            _logger?.LogWarning("Found unexpected ReplayVersionHistory: {FileVersion}", fileVersion);
        }

        if (fileVersion >= ReplayVersionHistory.HISTORY_CUSTOM_VERSIONS)
        {
            var customVersionCount = ReadInt32FromStream(stream, scratch);
            if (customVersionCount < 0)
            {
                throw new InvalidReplayException($"Invalid custom version count: {customVersionCount}");
            }

            SkipBytesFromStream(stream, (long)customVersionCount * 20);
        }

        var lengthInMs = ReadUInt32FromStream(stream, scratch);
        var networkVersion = ReadUInt32FromStream(stream, scratch);
        var changelist = ReadUInt32FromStream(stream, scratch);
        var friendlyName = ReadFStringFromStream(stream, scratch);
        var isLive = ReadUInt32FromStream(stream, scratch) >= 1u;
        DateTime timestamp = default;
        var isCompressed = false;
        var isEncrypted = false;
        ReadOnlyMemory<byte> encryptionKey = default;

        if (fileVersion >= ReplayVersionHistory.HISTORY_RECORDED_TIMESTAMP)
        {
            timestamp = DateTime.FromBinary(ReadInt64FromStream(stream, scratch));
        }

        if (fileVersion >= ReplayVersionHistory.HISTORY_COMPRESSION)
        {
            isCompressed = ReadUInt32FromStream(stream, scratch) >= 1u;
        }

        if (fileVersion >= ReplayVersionHistory.HISTORY_ENCRYPTION)
        {
            isEncrypted = ReadUInt32FromStream(stream, scratch) >= 1u;
            var size = ReadUInt32FromStream(stream, scratch);
            if (size > int.MaxValue)
            {
                throw new InvalidReplayException($"Invalid encryption key length: {size}");
            }

            if (size > 0)
            {
                if (stream.CanSeek && size > stream.Length - stream.Position)
                {
                    throw new EndOfStreamException($"Truncated encryption key: expected {size} bytes, remaining {stream.Length - stream.Position} bytes.");
                }

                var keyBuffer = new byte[(int)size];
                stream.ReadExactly(keyBuffer);
                encryptionKey = keyBuffer;
            }
            else
            {
                encryptionKey = Array.Empty<byte>();
            }
        }

        var info = new ReplayInfo
        {
            FileVersion = fileVersion,
            LengthInMs = lengthInMs,
            NetworkVersion = networkVersion,
            Changelist = changelist,
            FriendlyName = friendlyName,
            IsLive = isLive,
            Timestamp = timestamp,
            IsCompressed = isCompressed,
            IsEncrypted = isEncrypted,
            EncryptionKey = encryptionKey
        };

        if (!info.IsLive && info.IsEncrypted && info.EncryptionKey.Length == 0)
        {
            _logger?.LogError("ReadReplayInfo: Completed replay is marked encrypted but has no key!");
            throw new InvalidReplayException("Completed replay is marked encrypted but has no key!");
        }

        if (info.IsLive && info.IsEncrypted)
        {
            _logger?.LogError("ReadReplayInfo: Replay is marked encrypted but not yet marked as completed!");
            throw new InvalidReplayException("Replay is marked encrypted but not yet marked as completed!");
        }

        session.Replay.Info = info;
        return fileVersion;
    }

    private static uint ReadUInt32FromStream(Stream stream, Span<byte> scratch)
    {
        var slice = scratch[..4];
        stream.ReadExactly(slice);
        return BinaryPrimitives.ReadUInt32LittleEndian(slice);
    }

    private static int ReadInt32FromStream(Stream stream, Span<byte> scratch)
    {
        var slice = scratch[..4];
        stream.ReadExactly(slice);
        return BinaryPrimitives.ReadInt32LittleEndian(slice);
    }

    private static long ReadInt64FromStream(Stream stream, Span<byte> scratch)
    {
        stream.ReadExactly(scratch);
        return BinaryPrimitives.ReadInt64LittleEndian(scratch);
    }

    private static string ReadFStringFromStream(Stream stream, Span<byte> scratch)
    {
        var length = ReadInt32FromStream(stream, scratch);
        if (length == 0)
        {
            return string.Empty;
        }

        var isUnicode = length < 0;
        var byteCountLong = isUnicode ? -2L * length : length;
        if (byteCountLong <= 0 || byteCountLong > int.MaxValue)
        {
            throw new InvalidReplayException($"Invalid FString length: {length}");
        }

        var byteCount = (int)byteCountLong;
        if (stream.CanSeek && byteCount > stream.Length - stream.Position)
        {
            throw new EndOfStreamException($"Truncated FString: expected {byteCount} bytes, remaining {stream.Length - stream.Position} bytes.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var bytes = buffer.AsSpan(0, byteCount);
            stream.ReadExactly(bytes);
            return DecodeFString(bytes, isUnicode);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string DecodeFString(ReadOnlySpan<byte> bytes, bool isUnicode)
    {
        if (!isUnicode)
        {
            if (bytes.Length > 0 && bytes[^1] == 0)
            {
                bytes = bytes[..^1];
            }

            return Encoding.Default.GetString(bytes).Trim(' ');
        }

        if (bytes.Length >= 2 && bytes[^1] == 0 && bytes[^2] == 0)
        {
            bytes = bytes[..^2];
        }

        return Encoding.Unicode.GetString(bytes).Trim(' ');
    }

    private static async Task<string> ReadFStringAsyncDecode(
        byte[] buffer,
        int byteCount,
        bool isUnicode,
        Stream stream,
        CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(buffer.AsMemory(0, byteCount), cancellationToken).ConfigureAwait(false);
        return DecodeFString(buffer.AsSpan(0, byteCount), isUnicode);
    }

    private static void SkipBytesFromStream(Stream stream, long byteCount)
    {
        if (byteCount <= 0)
        {
            return;
        }

        if (stream.CanSeek)
        {
            var remaining = stream.Length - stream.Position;
            if (byteCount > remaining)
            {
                throw new EndOfStreamException($"Unexpected end of stream while skipping {byteCount} bytes (remaining {remaining} bytes).");
            }

            stream.Seek(byteCount, SeekOrigin.Current);
            return;
        }

        var skipBuffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(byteCount, 8192));
        try
        {
            var remaining = byteCount;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(remaining, skipBuffer.Length);
                stream.ReadExactly(skipBuffer.AsSpan(0, toRead));
                remaining -= toRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(skipBuffer);
        }
    }

    private static async Task SkipBytesAsync(Stream stream, long byteCount, CancellationToken cancellationToken)
    {
        if (byteCount <= 0)
        {
            return;
        }

        if (stream.CanSeek)
        {
            var remaining = stream.Length - stream.Position;
            if (byteCount > remaining)
            {
                throw new EndOfStreamException($"Unexpected end of stream while skipping {byteCount} bytes (remaining {remaining} bytes).");
            }

            stream.Seek(byteCount, SeekOrigin.Current);
            return;
        }

        var skipBuffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(byteCount, 8192));
        try
        {
            var remaining = byteCount;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(remaining, skipBuffer.Length);
                await stream.ReadExactlyAsync(skipBuffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                remaining -= toRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(skipBuffer);
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L3220
    /// </summary>
    protected internal virtual PacketState ReadPacket(FArchive archive) => ReadPacket(archive, DefaultSession);

    protected internal virtual PacketState ReadPacket(FArchive archive, ReplayParseSession session)
    {
        var bufferSize = archive.ReadInt32();
        if (bufferSize == 0)
        {
            return PacketState.End;
        }
        else if (bufferSize > 2048)
        {
            _logger?.LogWarning("ReadPacket: OutBufferSize > 2048");
            return PacketState.Error;
        }
        else if (bufferSize < 0)
        {
            _logger?.LogWarning("ReadPacket: OutBufferSize < 0");
            return PacketState.Error;
        }

        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L3338
        if (archive is BinaryReader binaryArchive && binaryArchive.TryReadMemoryBacking(bufferSize, out var arr, out var off))
        {
            ReceivedRawPacketDirect(arr, off, bufferSize, session);
        }
        else
        {
            ReceivedRawPacket(archive.ReadMemory(bufferSize), session);
        }

        return PacketState.Success;
    }

    private PacketState ReadPacketDirect(BinaryReader archive, ReplayParseSession session)
    {
        var bufferSize = archive.ReadInt32();
        if (bufferSize == 0)
        {
            return PacketState.End;
        }
        else if ((uint)bufferSize > 2048U)
        {
            _logger?.LogWarning(bufferSize < 0 ? "ReadPacket: OutBufferSize < 0" : "ReadPacket: OutBufferSize > 2048");
            return PacketState.Error;
        }

        if (archive.TryReadMemoryBacking(bufferSize, out var arr, out var off))
        {
            ReceivedRawPacketDirect(arr, off, bufferSize, session);
        }
        else
        {
            ReceivedRawPacket(archive.ReadMemory(bufferSize), session);
        }

        return PacketState.Success;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L2106
    /// </summary>
    protected internal virtual void ReadExternalData(FArchive archive) => ReadExternalData(archive, DefaultSession);

    protected internal virtual void ReadExternalData(FArchive archive, ReplayParseSession session)
    {
        while (true)
        {
            var externalDataNumBits = archive.ReadIntPacked();
            if (externalDataNumBits == 0)
            {
                return;
            }

            // Read net guid this payload belongs to
            var netGuid = archive.ReadIntPacked();

            _logger?.LogDebug("External data found for netguid {NetGuid}, bits: {NumBits}", netGuid, externalDataNumBits);

            var externalBytes = (int)((externalDataNumBits + 7) >> 3);
            session.NetGuidCache.ExternalData[netGuid] = new ExternalData()
            {
                Archive = new BinaryReader(archive.ReadBytes(externalBytes).ToArray())
                {
                    NetworkReplayVersion = archive.NetworkReplayVersion,
                    EngineNetworkVersion = archive.EngineNetworkVersion,
                    ReplayHeaderFlags = archive.ReplayHeaderFlags,
                    ReplayVersion = archive.ReplayVersion,
                    NetworkVersion = archive.NetworkVersion
                },
                NetGUID = netGuid
            };
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Classes/Engine/PackageMapClient.h#L64
    /// </summary>
    protected internal virtual NetFieldExport? ReadNetFieldExport(FArchive archive)
    {
        var isExported = archive.ReadBoolean();
        if (isExported)
        {
            var fieldExport = new NetFieldExport()
            {
                Handle = archive.ReadIntPacked(),
                CompatibleChecksum = archive.ReadUInt32()
            };

            if (archive.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_NETEXPORT_SERIALIZATION)
            {
                fieldExport.Name = archive.ReadFString();
                fieldExport.Type = archive.ReadFString();
            }
            else if (archive.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_NETEXPORT_SERIALIZE_FIX)
            {
                fieldExport.Name = archive.ReadFString();
            }
            else
            {
                fieldExport.Name = archive.ReadFName();
            }
            return fieldExport;
        }

        return null;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Classes/Engine/PackageMapClient.h#L133
    /// </summary>
    protected internal virtual NetFieldExportGroup ReadNetFieldExportGroupMap(FArchive archive)
    {
        var group = new NetFieldExportGroup()
        {
            PathName = archive.ReadFString(),
            PathNameIndex = archive.ReadIntPacked(),
            NetFieldExportsLength = archive.ReadIntPacked(),
        };
        group.NetFieldExports = new NetFieldExport[group.NetFieldExportsLength];

        for (var i = 0; i < group.NetFieldExportsLength; i++)
        {
            var netFieldExport = ReadNetFieldExport(archive);
            if (netFieldExport != null)
            {
                if (group.IsValidIndex(netFieldExport.Handle))
                {
                    group.NetFieldExports[netFieldExport.Handle] = netFieldExport;
                }
                else
                {
                    _logger?.LogWarning("ReadNetFieldExportGroupMap: Invalid NetFieldExport Handle {handle} for group {pathname} with length {length}", netFieldExport.Handle, group.PathName, group.NetFieldExportsLength);
                }
            }
        }
        return group;
    }


    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1348
    /// </summary>
    protected internal virtual void ReadExportData(FArchive archive) => ReadExportData(archive, DefaultSession);

    protected internal virtual void ReadExportData(FArchive archive, ReplayParseSession session)
    {
        ReadNetFieldExports(archive, session);
        ReadNetExportGuids(archive, session);
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1579
    /// </summary>
    protected internal virtual void ReadNetExportGuids(FArchive archive) => ReadNetExportGuids(archive, DefaultSession);

    protected internal virtual void ReadNetExportGuids(FArchive archive, ReplayParseSession session)
    {
        var numGuids = archive.ReadIntPacked();
        // TODO bIgnoreReceivedExportGUIDs ?
        for (var i = 0; i < numGuids; i++)
        {
            var size = archive.ReadInt32();
            session.ExportReader.FillBuffer(archive.ReadMemory(size));
            InternalLoadObject(session.ExportReader, true, session);
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1571
    /// </summary>
    protected internal virtual void ReadNetFieldExports(FArchive archive) => ReadNetFieldExports(archive, DefaultSession);

    protected internal virtual void ReadNetFieldExports(FArchive archive, ReplayParseSession session)
    {
        var numLayoutCmdExports = archive.ReadIntPacked();
        for (var i = 0; i < numLayoutCmdExports; i++)
        {
            var pathNameIndex = archive.ReadIntPacked();
            var isExported = archive.ReadIntPacked() == 1;
            NetFieldExportGroup? group;

            if (isExported)
            {
                var pathName = archive.ReadFString();
                var numExports = archive.ReadIntPacked();

                if (!session.NetGuidCache.NetFieldExportGroupMap.TryGetValue(pathName, out group))
                {
                    group = new NetFieldExportGroup
                    {
                        PathName = pathName,
                        PathNameIndex = pathNameIndex,
                        NetFieldExportsLength = numExports,
                        NetFieldExports = new NetFieldExport[numExports]
                    };
                    session.NetGuidCache.AddToExportGroupMap(pathName, group);
                }
                else if (numExports > group.NetFieldExportsLength)
                {
                    // Allow our exports to dynamically grow as more are encountered
                    var oldExports = group.NetFieldExports;

                    group.NetFieldExports = new NetFieldExport[numExports];
                    group.NetFieldExportsLength = numExports;

                    Array.Copy(oldExports, group.NetFieldExports, oldExports.Length);
                }

                //GuidCache->NetFieldExportGroupPathToIndex.Add(PathName, PathNameIndex);
                //GuidCache->NetFieldExportGroupIndexToGroup.Add(PathNameIndex, NetFieldExportGroup);
            }
            else
            {
                group = session.NetGuidCache.GetNetFieldExportGroupFromIndex(pathNameIndex);
            }

            var netField = ReadNetFieldExport(archive);
            if (group != null && netField != null)
            {
                if (group.IsValidIndex(netField.Handle))
                {
                    group.NetFieldExports[netField.Handle] = netField;
                }
                else
                {
                    _logger?.LogWarning("ReceiveNetFieldExports: Invalid NetFieldExport Handle {Handle} for group {GroupPath} with length {Length}", netField.Handle, group.PathName, group.NetFieldExportsLength);
                }
            }
            else
            {
                _logger?.LogInformation("ReceiveNetFieldExports: Unable to find NetFieldExportGroup for export.");
            }
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L2848
    /// </summary>
    protected internal virtual void ReadDemoFrameIntoPlaybackPackets(FArchive archive) => ReadDemoFrameIntoPlaybackPackets(archive, DefaultSession);

    protected internal virtual void ReadDemoFrameIntoPlaybackPackets(FArchive archive, ReplayParseSession session)
    {
        if (archive.NetworkVersion >= NetworkVersionHistory.HISTORY_MULTIPLE_LEVELS)
        {
            // currentLevelIndex
            archive.ReadInt32();
        }

        var timeSeconds = archive.ReadSingle();
        session.CurrentTimeSeconds = timeSeconds;
        _logger?.LogDebug("ReadDemoFrameIntoPlaybackPackets at {TimeSeconds}", timeSeconds);

        if (archive.NetworkVersion >= NetworkVersionHistory.HISTORY_LEVEL_STREAMING_FIXES)
        {
            ReadExportData(archive, session);
        }

        if (archive.HasLevelStreamingFixes())
        {
            var numStreamingLevels = archive.ReadIntPacked();
            for (var i = 0; i < numStreamingLevels; i++)
            {
                // levelName
                archive.ReadFString();
            }
        }
        else
        {
            var numStreamingLevels = archive.ReadIntPacked();
            for (var i = 0; i < numStreamingLevels; i++)
            {
                // packageName
                archive.ReadFString();
                // packageNameToLoad
                archive.ReadFString();
                // levelTransform
                archive.ReadFTransfrom();
            }
        }

        if (archive.HasLevelStreamingFixes())
        {
            // externalOffset
            archive.ReadUInt64();
        }

        // if (!bForLevelFastForward)
        // Load any custom external data in this frame
        ReadExternalData(archive, session);
        // else skip externalOffset

        if (archive.HasGameSpecificFrameData())
        {
            var skipExternalOffset = archive.ReadUInt64();
            if (skipExternalOffset > 0)
            {
                // ignore it for now
                archive.SkipBytes((int)skipExternalOffset);
            }
            // else skip externalOffset
        }

        var @continue = true;
        var hasLevelStreamingFixes = archive.HasLevelStreamingFixes();
        if (_useDirectPacketPipeline && archive is BinaryReader binaryArchive)
        {
            while (@continue)
            {
                if (hasLevelStreamingFixes)
                {
                    binaryArchive.ReadIntPacked();
                }

                @continue = ReadPacketDirect(binaryArchive, session) == PacketState.Success;
            }
        }
        else
        {
            while (@continue)
            {
                if (hasLevelStreamingFixes)
                {
                    // seenLevelIndex
                    archive.ReadIntPacked();
                }

                @continue = ReadPacket(archive, session) switch
                {
                    PacketState.End => false,
                    PacketState.Error => false,
                    PacketState.Success => true,
                    _ => false
                };
            }
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1409
    /// </summary>
    protected internal virtual void ReceiveNetFieldExportsCompat(FBitArchive bitArchive) => ReceiveNetFieldExportsCompat(bitArchive, DefaultSession);

    protected internal virtual void ReceiveNetFieldExportsCompat(FBitArchive bitArchive, ReplayParseSession session)
    {
        var numLayoutCmdExports = bitArchive.ReadUInt32();
        for (var i = 0; i < numLayoutCmdExports; i++)
        {
            var pathNameIndex = bitArchive.ReadIntPacked();
            NetFieldExportGroup? group;

            if (bitArchive.ReadBit())
            {
                var pathName = bitArchive.ReadFString();
                var numExports = bitArchive.ReadUInt32();

                if (!session.NetGuidCache.NetFieldExportGroupMap.TryGetValue(pathName, out group))
                {
                    group = new NetFieldExportGroup
                    {
                        PathName = pathName,
                        PathNameIndex = pathNameIndex,
                        NetFieldExportsLength = numExports,
                        NetFieldExports = new NetFieldExport[numExports]
                    };
                    session.NetGuidCache.AddToExportGroupMap(pathName, group);
                }
            }
            else
            {
                group = session.NetGuidCache.GetNetFieldExportGroupFromIndex(pathNameIndex);
            }

            var netField = ReadNetFieldExport(bitArchive);
            if (bitArchive.IsError)
            {
                _logger?.LogWarning("ReceiveNetFieldExportsCompat: error reading export {} of {}, aborting.", i, numLayoutCmdExports);
                break;
            }

            if (group != null && netField is not null && group.IsValidIndex(netField.Handle))
            {
                //netField.Incompatible = group.NetFieldExports[(int)netField.Handle].Incompatible;
                group.NetFieldExports[netField.Handle] = netField;
            }
            // ReceiveNetFieldExports: Invalid NetFieldExport Handle
            // InBunch.SetError();
        }
    }

    /// <summary>
    /// Loads a UObject from an FArchive stream. Reads object path if there, and tries to load object if its not already loaded
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L804
    /// </summary>
    protected internal virtual NetworkGUID InternalLoadObject(FArchive archive, bool isExportingNetGUIDBunch, int internalLoadObjectRecursionCount = 0)
        => InternalLoadObject(archive, isExportingNetGUIDBunch, DefaultSession, internalLoadObjectRecursionCount);

    protected internal virtual NetworkGUID InternalLoadObject(FArchive archive, bool isExportingNetGUIDBunch, ReplayParseSession session, int internalLoadObjectRecursionCount = 0)
        => new() { Value = ReadInternalLoadObjectValue(archive, isExportingNetGUIDBunch, session, internalLoadObjectRecursionCount) };

    private uint ReadInternalLoadObjectValue(FArchive archive, bool isExportingNetGUIDBunch, ReplayParseSession session, int internalLoadObjectRecursionCount = 0)
    {
        if (internalLoadObjectRecursionCount > 16)
        {
            _logger?.LogWarning("InternalLoadObject: Hit recursion limit.");
            return 0;
        }

        var netGuidValue = archive.ReadIntPacked();

        if (netGuidValue == 0)
        {
            return 0;
        }

        if (netGuidValue == 1 || isExportingNetGUIDBunch)
        {
            var flags = archive.ReadByteAsEnum<ExportFlags>();

            if (flags.HasFlag(ExportFlags.bHasPath))
            {
                // outerGuid
                ReadInternalLoadObjectValue(archive, true, session, internalLoadObjectRecursionCount + 1);
                var pathName = archive.ReadFString();

                if (flags.HasFlag(ExportFlags.bHasNetworkChecksum))
                {
                    // networkChecksum
                    archive.ReadUInt32();
                }

                if (isExportingNetGUIDBunch)
                {
                    session.NetGuidCache.NetGuidToPathName[netGuidValue] = pathName.RemoveAllPathPrefixes();
                }

                return netGuidValue;
            }
        }

        return netGuidValue;
    }


    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L1203
    /// </summary>
    protected internal virtual void ReceiveNetGUIDBunch(FBitArchive bitArchive) => ReceiveNetGUIDBunch(bitArchive, DefaultSession);

    protected internal virtual void ReceiveNetGUIDBunch(FBitArchive bitArchive, ReplayParseSession session)
    {
        var bHasRepLayoutExport = bitArchive.ReadBit();

        if (bHasRepLayoutExport)
        {
            // We need to keep this around to ensure we don't break backwards compatability.
            ReceiveNetFieldExportsCompat(bitArchive, session);
            return;
        }

        var numGUIDsInBunch = bitArchive.ReadInt32();
        if (numGUIDsInBunch > MAX_GUID_COUNT)
        {
            _logger?.LogWarning("UPackageMapClient::ReceiveNetGUIDBunch: NumGUIDsInBunch > MAX_GUID_COUNT ({NumGuids})", numGUIDsInBunch);
            return;
        }

        var numGUIDsRead = 0;
        while (numGUIDsRead < numGUIDsInBunch)
        {
            ReadInternalLoadObjectValue(bitArchive, true, session);
            numGUIDsRead++;
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L384
    /// </summary>
    protected internal virtual void ReceivedRawBunch(DataBunch bunch) =>
        ReceivedRawBunch(bunch, DefaultSession);

    protected internal virtual void ReceivedRawBunch(DataBunch bunch, ReplayParseSession session) =>
        // bDeleted =
        ReceivedNextBunch(bunch, session);// if (bDeleted) return;// else { We shouldn't hit this path on 100% reliable connections }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L517
    /// </summary>
    protected internal virtual void ReceivedNextBunch(DataBunch bunch) => ReceivedNextBunch(bunch, DefaultSession);

    protected internal virtual void ReceivedNextBunch(DataBunch bunch, ReplayParseSession session)
        => ReceivedNextBunchCore(bunch, session);

    private void ReceivedNextBunchCore(DataBunch bunch, ReplayParseSession session)
    {
        // We received the next bunch. Basically at this point:
        // -We know this is in order if reliable
        // -We dont know if this is partial or not
        // If its not a partial bunch, of it completes a partial bunch, we can call ReceivedSequencedBunch to actually handle it

        // Note this bunch's retirement.
        if (bunch.bReliable)
        {
            // Reliables should be ordered properly at this point
            //check(Bunch.ChSequence == Connection->InReliable[Bunch.ChIndex] + 1);
            session.InReliable = bunch.ChSequence;
        }

        if (bunch.bPartial)
        {
            if (bunch.bPartialInitial)
            {
                if (session.PartialBunch != null)
                {
                    if (!session.PartialBunch.bPartialFinal)
                    {
                        if (session.PartialBunch.bReliable)
                        {
                            if (bunch.bReliable)
                            {
                                _logger?.LogWarning("Reliable initial partial trying to destroy reliable initial partial");
                                return;
                            }
                            _logger?.LogWarning("Unreliable initial partial trying to destroy unreliable initial partial");
                            return;

                        }
                        // Incomplete partial bunch.
                    }
                    session.PartialBunch = null;
                }

                // InPartialBunch = new FInBunch(Bunch, false);
                if (bunch.Archive is NetBitReader initialReader && ReferenceEquals(initialReader, session.PartialChunkReader))
                {
                    var requiredBytes = (initialReader.LastBit + 7) >> 3;
                    if (session.PartialBunchBuffer.Length < requiredBytes)
                    {
                        session.PartialBunchBuffer = new byte[Math.Max(requiredBytes, session.PartialBunchBuffer.Length * 2)];
                    }

                    session.PartialChunkBuffer.AsSpan(0, requiredBytes).CopyTo(session.PartialBunchBuffer);
                    session.PartialBunchByteLength = requiredBytes;
                    session.PartialBunchReader.FillBufferDirect(session.PartialBunchBuffer, 0, requiredBytes, initialReader.LastBit);
                    session.PartialBunchReader.Seek(initialReader.Position, SeekOrigin.Begin);
                    session.PartialBunchReader.EngineNetworkVersion = initialReader.EngineNetworkVersion;
                    session.PartialBunchReader.NetworkVersion = initialReader.NetworkVersion;
                    session.PartialBunchReader.ReplayHeaderFlags = initialReader.ReplayHeaderFlags;
                    session.PartialBunchReader.NetworkReplayVersion = initialReader.NetworkReplayVersion;
                    session.PartialBunchScratch.CopyFrom(bunch);
                    session.PartialBunchScratch.Archive = session.PartialBunchReader;
                    session.PartialBunch = session.PartialBunchScratch;
                }
                else
                {
                    session.PartialBunch = new DataBunch(bunch);
                    session.PartialBunchByteLength = 0;
                }
                var bitsLeft = bunch.Archive.GetBitsLeft();
                if (!bunch.bHasPackageMapExports && bitsLeft > 0)
                {
                    if (bitsLeft % 8 != 0)
                    {
                        _logger?.LogWarning("Corrupt partial bunch. Initial partial bunches are expected to be byte-aligned. BitsLeft = {RemainingBits}.", bitsLeft % 8);
                        return;
                    }

                    //PartialBunch.Archive.AppendDataFromChecked(bunch.Archive.ReadBytes(bitsLeft / 8), bitsLeft);
                }
                else
                {
                    _logger?.LogInformation("Received New partial bunch. It only contained NetGUIDs.");
                }

                return;
            }
            else
            {
                // Merge in next partial bunch to InPartialBunch if:
                // -We have a valid InPartialBunch
                // -The current InPartialBunch wasn't already complete
                // -ChSequence is next in partial sequence
                // -Reliability flag matches
                var bSequenceMatches = false;

                if (session.PartialBunch != null)
                {
                    var bReliableSequencesMatches = bunch.ChSequence == session.PartialBunch.ChSequence + 1;
                    var bUnreliableSequenceMatches = bReliableSequencesMatches || (bunch.ChSequence == session.PartialBunch.ChSequence);

                    // Unreliable partial bunches use the packet sequence, and since we can merge multiple bunches into a single packet,
                    // it's perfectly legal for the ChSequence to match in this case.
                    // Reliable partial bunches must be in consecutive order though
                    bSequenceMatches = session.PartialBunch.bReliable ? bReliableSequencesMatches : bUnreliableSequenceMatches;
                }

                // if (InPartialBunch && !InPartialBunch->bPartialFinal && bSequenceMatches && InPartialBunch->bReliable == Bunch.bReliable)
                if (session.PartialBunch != null && !session.PartialBunch.bPartialFinal && bSequenceMatches && session.PartialBunch.bReliable == bunch.bReliable)
                {
                    var bitsLeft = bunch.Archive.GetBitsLeft();
                    _logger?.LogDebug("Merging Partial Bunch: {BitsLeft} bits", bitsLeft);
                    if (!bunch.bHasPackageMapExports && bitsLeft > 0)
                    {
                        if (ReferenceEquals(session.PartialBunch.Archive, session.PartialBunchReader))
                        {
                            var appendBytes = (bitsLeft + 7) >> 3;
                            var neededBytes = session.PartialBunchByteLength + appendBytes;
                            if (session.PartialBunchBuffer.Length < neededBytes)
                            {
                                var newBuffer = new byte[Math.Max(neededBytes, session.PartialBunchBuffer.Length * 2)];
                                session.PartialBunchBuffer.AsSpan(0, session.PartialBunchByteLength).CopyTo(newBuffer);
                                session.PartialBunchBuffer = newBuffer;
                            }

                            bunch.Archive.ReadBits(session.PartialBunchBuffer.AsSpan(session.PartialBunchByteLength, appendBytes), bitsLeft);
                            session.PartialBunchByteLength = neededBytes;
                            session.PartialBunchReader.UpdateDirectBuffer(
                                session.PartialBunchBuffer,
                                neededBytes,
                                session.PartialBunchReader.LastBit + bitsLeft);
                        }
                        else
                        {
                            session.PartialBunch.Archive.AppendDataFromChecked(bunch.Archive.ReadBits(bitsLeft), bitsLeft);
                        }
                    }

                    // Only the final partial bunch should ever be non byte aligned. This is enforced during partial bunch creation
                    // This is to ensure fast copies/appending of partial bunches. The final partial bunch may be non byte aligned.
                    if (!bunch.bHasPackageMapExports && !bunch.bPartialFinal && (bitsLeft % 8 != 0))
                    {
                        _logger?.LogWarning("Corrupt partial bunch. Non-final partial bunches are expected to be byte-aligned.");
                        return;
                    }

                    // Advance the sequence of the current partial bunch so we know what to expect next
                    session.PartialBunch.ChSequence = bunch.ChSequence;

                    if (bunch.bPartialFinal)
                    {
                        _logger?.LogDebug("Completed Partial Bunch.");

                        if (bunch.bHasPackageMapExports)
                        {
                            _logger?.LogWarning("Corrupt partial bunch. Final partial bunch has package map exports.");
                            return;
                        }

                        // HandleBunch = InPartialBunch;
                        session.PartialBunch.bPartialFinal = true;
                        session.PartialBunch.bClose = bunch.bClose;
                        session.PartialBunch.bDormant = bunch.bDormant;
                        session.PartialBunch.CloseReason = bunch.CloseReason;
                        session.PartialBunch.bIsReplicationPaused = bunch.bIsReplicationPaused;
                        session.PartialBunch.bHasMustBeMappedGUIDs = bunch.bHasMustBeMappedGUIDs;
                        if (_useDirectPacketPipeline)
                        {
                            ReceivedSequencedBunchCore(session.PartialBunch, session);
                        }
                        else
                        {
                            ReceivedSequencedBunch(session.PartialBunch, session);
                        }
                        return;
                    }
                    return;
                }
                else
                {
                    // Merge problem - delete InPartialBunch. This is mainly so that in the unlikely chance that ChSequence wraps around, we wont merge two completely separate partial bunches.
                    // We shouldn't hit this path on 100% reliable connections
                    _logger?.LogWarning("Merge problem:  We shouldn't hit this path on 100% reliable connections");
                    return;
                }
            }
        }

        // Receive it in sequence.
        if (_useDirectPacketPipeline)
        {
            ReceivedSequencedBunchCore(bunch, session);
        }
        else
        {
            ReceivedSequencedBunch(bunch, session);
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L348
    /// </summary>
    protected internal virtual bool ReceivedSequencedBunch(DataBunch bunch) => ReceivedSequencedBunch(bunch, DefaultSession);

    protected internal virtual bool ReceivedSequencedBunch(DataBunch bunch, ReplayParseSession session)
        => ReceivedSequencedBunchCore(bunch, session);

    private bool ReceivedSequencedBunchCore(DataBunch bunch, ReplayParseSession session)
    {
        if (_useDirectPacketPipeline)
        {
            ReceivedActorBunchCore(bunch, session);
        }
        else
        {
            ReceivedActorBunch(bunch, session);
        }

        // We have fully received the bunch, so process it.
        if (bunch.bClose)
        {
            //ConditionalCleanUp(false, Bunch.CloseReason);
            // lots of stuff is happening here, but maybe this is enough... :)
            session.Channels[bunch.ChIndex] = null;
            bunch.Channel = null;
            OnChannelClosed(session, bunch.ChIndex, session.Channels[bunch.ChIndex]?.Actor?.ActorNetGUID);
            return true;
        }

        return false;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L2298
    /// </summary>
    protected internal virtual void ReceivedActorBunch(DataBunch bunch) => ReceivedActorBunch(bunch, DefaultSession);

    protected internal virtual void ReceivedActorBunch(DataBunch bunch, ReplayParseSession session)
        => ReceivedActorBunchCore(bunch, session);

    private void ReceivedActorBunchCore(DataBunch bunch, ReplayParseSession session)
    {
        if (bunch.bHasMustBeMappedGUIDs)
        {
            var numMustBeMappedGUIDs = bunch.Archive.ReadUInt16();
            for (var i = 0; i < numMustBeMappedGUIDs; i++)
            {
                // guid
                bunch.Archive.ReadIntPacked();
            }
        }

        if (_useDirectPacketPipeline && bunch.Archive is NetBitReader directBunchReader)
        {
            ProcessBunchCore(bunch, directBunchReader, session);
        }
        else
        {
            ProcessBunch(bunch, session);
        }
    }

    /// <summary>
    /// https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e715111a271/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L490
    /// </summary>
    protected internal virtual FVector ConditionallySerializeQuantizedVector(FBitArchive archive, double defaultX, double defaultY, double defaultZ)
    {
        var bWasSerialized = archive.ReadBit();
        if (bWasSerialized)
        {
            var bShouldQuantize = (archive.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_OPTIONALLY_QUANTIZE_SPAWN_INFO) || archive.ReadBit();
            return bShouldQuantize ? archive.ReadPackedVector(10, 24) : archive.ReadFVector();
        }

        return new FVector(defaultX, defaultY, defaultZ);
    }

    protected internal virtual FVector ConditionallySerializeQuantizedVector(FBitArchive archive, FVector defaultVector)
    {
        var bWasSerialized = archive.ReadBit();
        if (bWasSerialized)
        {
            var bShouldQuantize = (archive.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_OPTIONALLY_QUANTIZE_SPAWN_INFO) || archive.ReadBit();
            return bShouldQuantize ? archive.ReadPackedVector(10, 24) : archive.ReadFVector();
        }

        return defaultVector;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L2411
    /// </summary>
    protected internal virtual void ProcessBunch(DataBunch bunch) => ProcessBunch(bunch, DefaultSession);

    protected internal virtual void ProcessBunch(DataBunch bunch, ReplayParseSession session)
        => ProcessBunchCore(bunch, bunch.Archive as NetBitReader, session);

    private void ProcessBunchCore(DataBunch bunch, NetBitReader? directArchive, ReplayParseSession session)
    {
        var channel = bunch.Channel ??= session.Channels[bunch.ChIndex];

        if (channel != null && channel.Actor is null)
        {
            if (!bunch.bOpen)
            {
                _logger?.LogWarning("New actor channel received non-open packet.");
                return;
            }

            var inActor = new Actor
            {
                // Initialize client if first time through.

                // SerializeNewActor
                // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/PackageMapClient.cpp#L257
                ActorNetGUID = InternalLoadObject(bunch.Archive, false, session)
            };

            if (bunch.Archive.AtEnd() && inActor.ActorNetGUID.IsDynamic())
            {
                return;
            }

            if (inActor.ActorNetGUID.IsDynamic())
            {
                inActor.Archetype = InternalLoadObject(bunch.Archive, false, session);

                if (bunch.Archive.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_NEW_ACTOR_OVERRIDE_LEVEL)
                {
                    inActor.Level = InternalLoadObject(bunch.Archive, false, session);
                }

                inActor.Location = ConditionallySerializeQuantizedVector(bunch.Archive, 0, 0, 0);

                if (bunch.Archive.ReadBit())
                {
                    inActor.Rotation = bunch.Archive.ReadRotationShort();
                }
                else
                {
                    inActor.Rotation = FRotator.Zero;
                }

                inActor.Scale = ConditionallySerializeQuantizedVector(bunch.Archive, 1, 1, 1);
                inActor.Velocity = ConditionallySerializeQuantizedVector(bunch.Archive, 0, 0, 0);
            }

            channel.Actor = inActor;
            OnChannelOpened(session, channel.ChannelIndex, inActor.ActorNetGUID);

            // OnActorChannelOpen
            // see https://github.com/EpicGames/UnrealEngine/blob/6c20d9831a968ad3cb156442bebb41a883e62152/Engine/Source/Runtime/Engine/Private/PlayerController.cpp#L1338
            if (session.NetGuidCache.TryGetPathName(channel.ArchetypeId ?? 0, out var path))
            {
                if (session.NetFieldParser.PlayerControllerGroups.Contains(path))
                {
                    // netPlayerIndex
                    bunch.Archive.ReadByte();
                }
            }
        }

        //  Read chunks of actor content
        var direct = _useDirectPacketPipeline && directArchive is not null;
        while (!(direct ? directArchive!.AtEnd() : bunch.Archive.AtEnd()))
        {
            var repObject = direct
                ? ReadContentBlockPayloadCore(bunch, directArchive!, out var bObjectDeleted, out var bHasRepLayout, out var payload, session)
                : ReadContentBlockPayload(bunch, out bObjectDeleted, out bHasRepLayout, out payload, session);

            // Infinite-loop guard (matches UE UActorChannel::ProcessBunch, which checks Bunch.IsError()
            // immediately after ReadContentBlockPayload). A desynced/overrun content block leaves the
            // archive errored with its read position frozen below the end (BitReader no-ops further reads
            // once IsError is set), so AtEnd() never trips and the `payload is null` continue below spins
            // forever — observed hanging the full 180s parse timeout on certain build-41 replays. The
            // IsError check farther down was unreachable in that path because the null-payload continue
            // fired first.
            if (direct ? directArchive!.IsError : bunch.Archive.IsError)
            {
                _logger?.LogWarning("UActorChannel::ProcessBunch: ReadContentBlockPayload errored; aborting bunch {BunchIndex}", session.BunchIndex);
                break;
            }

            if (payload is null)
            {
                continue;
            }

            if (direct)
            {
                directArchive!.SetTempEnd((int)payload, FBitArchiveEndIndex.CONTENT_BLOCK_PAYLOAD);

                if (!bObjectDeleted)
                {
                    if (directArchive.IsError)
                    {
                        _logger?.LogWarning("UActorChannel::ReceivedBunch: ReadContentBlockPayload FAILED. bunch: {BunchIndex}", session.BunchIndex);
                        directArchive.RestoreTempEnd(FBitArchiveEndIndex.CONTENT_BLOCK_PAYLOAD);
                        break;
                    }

                    if (repObject is not null && !directArchive.AtEnd())
                    {
                        if (!ReceivedReplicatorBunchCore(bunch, directArchive, repObject, bHasRepLayout, session))
                        {
                            _logger?.LogInformation("UActorChannel::ProcessBunch: Replicator.ReceivedBunch returned false");
                        }
                    }
                }

                directArchive.RestoreTempEnd(FBitArchiveEndIndex.CONTENT_BLOCK_PAYLOAD);
                continue;
            }

            bunch.Archive.SetTempEnd((int)payload, FBitArchiveEndIndex.CONTENT_BLOCK_PAYLOAD);
            try
            {
                if (bObjectDeleted)
                {
                    continue;
                }

                if (bunch.Archive.IsError)
                {
                    _logger?.LogWarning("UActorChannel::ReceivedBunch: ReadContentBlockPayload FAILED. bunch: {BunchIndex}", session.BunchIndex);
                    break;
                }

                if (repObject is null || bunch.Archive.AtEnd())
                {
                    // Nothing else in this block, continue on (should have been a delete or create block)
                    continue;
                }

                var ok = ReceivedReplicatorBunch(bunch, bunch.Archive, repObject, bHasRepLayout, session);
                if (!ok)
                {
                    _logger?.LogInformation("UActorChannel::ProcessBunch: Replicator.ReceivedBunch returned false");
                    continue;
                }
            }
            finally
            {
                bunch.Archive.RestoreTempEnd(FBitArchiveEndIndex.CONTENT_BLOCK_PAYLOAD);
            }
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/DataReplication.cpp#L896
    /// </summary>
    protected internal virtual bool ReceivedReplicatorBunch(DataBunch bunch, FBitArchive archive, uint? repObject, bool bHasRepLayout)
        => ReceivedReplicatorBunch(bunch, archive, repObject, bHasRepLayout, DefaultSession);

    protected internal virtual bool ReceivedReplicatorBunch(DataBunch bunch, FBitArchive archive, uint? repObject, bool bHasRepLayout, ReplayParseSession session)
        => ReceivedReplicatorBunchCore(bunch, archive, repObject, bHasRepLayout, session);

    private bool ReceivedReplicatorBunchCore(DataBunch bunch, FBitArchive archive, uint? repObject, bool bHasRepLayout, ReplayParseSession session)
    {
        NetFieldExportGroup? netFieldExportGroup;
        if (repObject is not { } repGuid)
        {
            return true;
        }

        var channel = bunch.Channel ??= session.Channels[bunch.ChIndex];
        var concreteCache = session.NetGuidCache as NetGuidCache;
        if (channel is not null
            && concreteCache is not null
            && channel.CachedActorExportGroupKey == repGuid
            && channel.CachedActorExportGroupVersion == concreteCache.ExportGroupMapVersion)
        {
            netFieldExportGroup = channel.CachedActorExportGroup;
        }
        else
        {
            netFieldExportGroup = concreteCache is not null
                ? concreteCache.GetNetFieldExportGroup(repGuid)
                : session.NetGuidCache.GetNetFieldExportGroup(repObject);

            if (channel is not null && concreteCache is not null && (channel.ArchetypeId ?? channel.ActorId) == repGuid)
            {
                channel.CachedActorExportGroup = netFieldExportGroup;
                channel.CachedActorExportGroupKey = repGuid;
                channel.CachedActorExportGroupVersion = concreteCache.ExportGroupMapVersion;
            }
        }

        if (netFieldExportGroup is null)
        {
            //_logger?.LogWarning($"Failed group. {bunch.ChIndex}");
            return true;
        }

        // Handle replayout properties
        if (bHasRepLayout)
        {
            var propsOk = _useDirectPacketPipeline
                ? ReceivePropertiesCore(archive, netFieldExportGroup, bunch.ChIndex, out _, session)
                : ReceiveProperties(archive, netFieldExportGroup, bunch.ChIndex, out _, session);
            if (!propsOk)
            {
                return false;
            }

            if (concreteCache is null || concreteCache.ExternalData.Count > 0)
            {
                if (_useDirectPacketPipeline)
                {
                    ReceiveExternalDataCore(netFieldExportGroup, bunch.ChIndex, session);
                }
                else
                {
                    ReceiveExternalData(netFieldExportGroup, bunch.ChIndex, session);
                }
            }
        }

        // moved from ReadFieldHeaderAndPayload to here to save a search for ClassNetCache if not needed
        var directArchive = archive as NetBitReader;
        if (directArchive is not null ? directArchive.AtEnd() : archive.AtEnd())
        {
            return true;
        }

        var useFullName = bunch.Archive.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_CLASSNETCACHE_FULLNAME;
        var hasClassNetCache = concreteCache is not null
            ? concreteCache.TryGetClassNetCache(netFieldExportGroup, out var classNetCache, useFullName)
            : session.NetGuidCache.TryGetClassNetCache(netFieldExportGroup.PathName, out classNetCache, useFullName);

        if (!hasClassNetCache || classNetCache is null)
        {
            _logger?.LogDebug("Couldnt find ClassNetCache for {GroupPath}", netFieldExportGroup.PathName);
            return false;
        }

        sbyte willRead = classNetCache.CachedWillReadClassNetCache;
        if (willRead < 0)
        {
            willRead = session.NetFieldParser.WillReadClassNetCache(classNetCache.PathName) ? (sbyte)1 : (sbyte)0;
            classNetCache.CachedWillReadClassNetCache = willRead;
        }

        if (willRead == 0)
        {
            return true;
        }

        // Read fields from stream
        while (_useDirectPacketPipeline && directArchive is not null
            ? ReadFieldHeaderAndPayloadCore(directArchive, classNetCache, out var fieldCache, out var payload)
            : ReadFieldHeaderAndPayload(archive, classNetCache, out fieldCache, out payload))
        {
            if (payload is null)
            {
                continue;
            }

            if (directArchive is not null)
            {
                directArchive.SetTempEnd((int)payload, FBitArchiveEndIndex.FIELD_HEADER_PAYLOAD);
            }
            else
            {
                archive.SetTempEnd((int)payload, FBitArchiveEndIndex.FIELD_HEADER_PAYLOAD);
            }
            try
            {
                if (fieldCache == null)
                {
                    _logger?.LogInformation("ReceivedBunch: FieldCache == nullptr: {ClassNetCachePath}", classNetCache.PathName);
                    continue;
                }

                if (fieldCache.Incompatible)
                {
                    // We've already warned about this property once, so no need to continue to do so
                    _logger?.LogDebug("ReceivedBunch: FieldCache->bIncompatible == true: {FieldName}", fieldCache.Name);
                    continue;
                }

                if (archive is null || archive.IsError || archive.AtEnd())
                {
                    _logger?.LogDebug("ReceivedBunch: reader == nullptr or IsError: {ClassNetCachePath}", classNetCache.PathName);
                    continue;
                }

                var directNetParser = session.NetFieldParser as NetFieldParser;
                bool hasClassNetProp;
                string classPropPath;
                bool classPropIsFunc;
                bool classPropIsCustom;
                bool classPropChecksum;
                if (directNetParser is not null)
                {
                    hasClassNetProp = directNetParser.TryGetClassNetCachePropertyCached(fieldCache, classNetCache.PathName, out var cachedProp);
                    if (hasClassNetProp && cachedProp is not null)
                    {
                        classPropPath = cachedProp.PathName;
                        classPropIsFunc = cachedProp.IsFunction;
                        classPropIsCustom = cachedProp.IsCustomStruct;
                        classPropChecksum = cachedProp.EnablePropertyChecksum;
                    }
                    else
                    {
                        classPropPath = string.Empty;
                        classPropIsFunc = false;
                        classPropIsCustom = false;
                        classPropChecksum = false;
                    }
                }
                else if (session.NetFieldParser.TryGetClassNetCacheProperty(fieldCache.Name, classNetCache.PathName, out var classNetProperty))
                {
                    hasClassNetProp = true;
                    classPropPath = classNetProperty.PathName;
                    classPropIsFunc = classNetProperty.IsFunction;
                    classPropIsCustom = classNetProperty.IsCustomStruct;
                    classPropChecksum = classNetProperty.EnablePropertyChecksum;
                }
                else
                {
                    hasClassNetProp = false;
                    classPropPath = string.Empty;
                    classPropIsFunc = false;
                    classPropIsCustom = false;
                    classPropChecksum = false;
                }

                if (hasClassNetProp)
                {
                    if (classPropIsFunc)
                    {
                        // Handle function call
                        var functionGroup = session.NetGuidCache.GetNetFieldExportGroup(classPropPath);
                        if (!ReceivedRPC(archive, functionGroup, bunch.ChIndex, session))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        // Handle property
                        if (classPropIsCustom)
                        {
                            if (!ReceiveCustomProperty(archive, classNetCache, fieldCache, bunch.ChIndex, session))
                            {
                                _logger?.LogWarning("Failed to parse custom property {pathName} {name} (bunchIndex: {bunchIndex})", classNetCache.PathName, fieldCache.Name, session.BunchIndex);
                                continue;
                            }
                        }
                        else
                        {
                            var group = session.NetGuidCache.GetNetFieldExportGroup(classPropPath);
                            if (group is null || !session.NetFieldParser.WillReadType(group.PathName))
                            {
                                continue;
                            }

                            if (!ReceiveCustomDeltaProperty(archive, group, bunch.ChIndex, classPropChecksum, session))
                            {
                                //FieldCache->bIncompatible = true; TODO?
                                _logger?.LogWarning("Failed to parse custom delta property {name} (bunchIndex: {bunchIndex})", fieldCache.Name, session.BunchIndex);
                                continue;
                            }
                        }
                    }
                }
                else
                {
                    _logger?.LogDebug("Skipping struct {name} from group {pathName}", fieldCache.Name, classNetCache.PathName);
                }
            }
            finally
            {
                if (payload is not null)
                {
                    archive.RestoreTempEnd(FBitArchiveEndIndex.FIELD_HEADER_PAYLOAD);
                }
            }
        }

        return true;
    }

    /// <summary>
    /// If there is any <see cref="ExternalData"> for this group and netguid, read it and pass it back.
    /// There is no info in UE on how to handle external data.
    /// </summary>
    protected internal virtual bool ReceiveExternalData(NetFieldExportGroup group, uint channelIndex)
        => ReceiveExternalData(group, channelIndex, DefaultSession);

    protected internal virtual bool ReceiveExternalData(NetFieldExportGroup group, uint channelIndex, ReplayParseSession session)
        => ReceiveExternalDataCore(group, channelIndex, session);

    private bool ReceiveExternalDataCore(NetFieldExportGroup group, uint channelIndex, ReplayParseSession session)
    {
        var channel = session.Channels[channelIndex];
        if (channel is null)
        {
            _logger?.LogError("No channel found for {ChannelIndex}", channelIndex);
            return false;
        }

        if (session.NetGuidCache.ExternalData.Count == 0)
        {
            return true;
        }

        if (channel.Actor?.ActorNetGUID is { } actorGuid
            && session.NetGuidCache.TryGetExternalData(actorGuid.Value, out var externalData))
        {
            if (channel.IsIgnoringGroup(group.PathName))
            {
                _logger?.LogInformation("Ignoring channel for type {GroupPath}", group.PathName);
                return false;
            }

            _logger?.LogDebug("ReceiveExternalData: group {GroupPath}", group.PathName);
            OnExternalDataRead(session, channelIndex, externalData);
        }

        return true;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/DataReplication.cpp#L1158
    /// see https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e715111a271/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L5801
    /// </summary>
    protected internal virtual bool ReceivedRPC(FBitArchive reader, NetFieldExportGroup? netFieldExportGroup, uint channelIndex)
        => ReceivedRPC(reader, netFieldExportGroup, channelIndex, DefaultSession);

    protected internal virtual bool ReceivedRPC(FBitArchive reader, NetFieldExportGroup? netFieldExportGroup, uint channelIndex, ReplayParseSession session)
    {
        if (netFieldExportGroup is null)
        {
            _logger?.LogWarning("ReceivedRPC: ReceivePropertiesForRPC - netFieldExportGroup is null");
            return false;
        }

        ReceiveProperties(reader, netFieldExportGroup, channelIndex, out _, session);

        if (reader.IsError)
        {
            _logger?.LogWarning("ReceivedRPC: ReceivePropertiesForRPC - Reader.IsError() == true (bunch: {BunchIndex})", session.BunchIndex);
            return false;
        }

        if (session.Channels[channelIndex]?.IsIgnoringGroup(netFieldExportGroup.PathName) != true && session.NetFieldParser.WillReadType(netFieldExportGroup.PathName) && !reader.AtEnd())
        {
            _logger?.LogWarning("ReceivedRPC: ReceivePropertiesForRPC - Mismatch read. (bunch: {BunchIndex})", session.BunchIndex);
            return false;
        }

        return true;
    }

    /// <summary>
    /// We didnt really know how certain properties were parsed, so we mark those with <see cref="NetFieldParser.ClassNetCachePropertyInfo.IsCustomStruct"/>
    /// and we deserialize and/or resolve them 'manually' here.
    /// </summary>
    /// <param name="reader"></param>
    /// <param name="fieldCache"></param>
    /// <param name="channelIndex"></param>
    /// <returns></returns>
    protected internal virtual bool ReceiveCustomProperty(FBitArchive reader, NetFieldExportGroup classNetCache, NetFieldExport fieldCache, uint channelIndex)
        => ReceiveCustomProperty(reader, classNetCache, fieldCache, channelIndex, DefaultSession);

    protected internal virtual bool ReceiveCustomProperty(FBitArchive reader, NetFieldExportGroup classNetCache, NetFieldExport fieldCache, uint channelIndex, ReplayParseSession session)
    {
        var export = session.NetFieldParser.CreatePropertyType(classNetCache.PathName, fieldCache.Name);
        if (export != null)
        {
            var numBits = reader.GetBitsLeft();
            if (reader is NetBitReader directReader)
            {
                export.Serialize(directReader);

                if (directReader.IsError)
                {
                    _logger?.LogWarning("Custom Property {FieldName} caused error when reading (bits: {LastBit})", fieldCache.Name, numBits);
                }

                if (!directReader.AtEnd())
                {
                    _logger?.LogWarning("Custom Property {name} didnt read proper number of bits: {bitsLeft} out of {bits}", fieldCache.Name, (numBits - directReader.GetBitsLeft()), numBits);
                }
            }
            else
            {
                session.CmdReader.FillBitsFrom(reader, numBits);
                export.Serialize(session.CmdReader);

                if (session.CmdReader.IsError)
                {
                    _logger?.LogWarning("Custom Property {FieldName} caused error when reading (bits: {LastBit})", fieldCache.Name, session.CmdReader.LastBit);
                }

                if (!session.CmdReader.AtEnd())
                {
                    _logger?.LogWarning("Custom Property {name} didnt read proper number of bits: {bitsLeft} out of {bits}", fieldCache.Name, (session.CmdReader.LastBit - session.CmdReader.GetBitsLeft()), session.CmdReader.LastBit);
                }
            }

            (export as IResolvable)?.Resolve(session.NetGuidCache);

            OnExportRead(session, channelIndex, export as INetFieldExportGroup);

            return true;
        }
        return false;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e715111a271/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L3744
    /// </summary>
    protected internal virtual bool ReceiveCustomDeltaProperty(FBitArchive reader, NetFieldExportGroup group, uint channelIndex, bool enablePropertyChecksum)
        => ReceiveCustomDeltaProperty(reader, group, channelIndex, enablePropertyChecksum, DefaultSession);

    protected internal virtual bool ReceiveCustomDeltaProperty(FBitArchive reader, NetFieldExportGroup group, uint channelIndex, bool enablePropertyChecksum, ReplayParseSession session)
    {
        if (reader.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_FAST_ARRAY_DELTA_STRUCT)
        {
            // bSupportsFastArrayDeltaStructSerialization
            reader.ReadBit();
        }

        // TODO when to read this
        // Receive array index (static sized array, i.e. MemberVariable[4])
        //var staticArrayIndex = reader.ReadIntPacked();

        // We should only be receiving custom delta properties (since RepLayout handles the rest)
        if (NetDeltaSerialize(reader, group, channelIndex, enablePropertyChecksum, session))
        {
            // Successfully received it.
            return true;
        }

        return false;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e715111a271/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L895
    /// </summary>
    protected internal virtual FFastArraySerializerHeader NetDeltaSerializeHeader(FBitArchive reader) => new()
    {
        ArrayReplicationKey = reader.ReadInt32(),
        BaseReplicationKey = reader.ReadInt32(),
        NumDeletes = reader.ReadInt32(),
        NumChanged = reader.ReadInt32()
    };

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e715111a271/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L1064
    /// </summary>
    protected internal virtual bool NetDeltaSerialize(FBitArchive reader, NetFieldExportGroup group, uint channelIndex, bool enablePropertyChecksum)
        => NetDeltaSerialize(reader, group, channelIndex, enablePropertyChecksum, DefaultSession);

    protected internal virtual bool NetDeltaSerialize(FBitArchive reader, NetFieldExportGroup group, uint channelIndex, bool enablePropertyChecksum, ReplayParseSession session)
    {
        // https://github.com/EpicGames/UnrealEngine/blob/8776a8e357afff792806b997fbbd8e71511a271/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L6302
        // DeltaSerializeFastArrayProperty

        // Read header
        var header = NetDeltaSerializeHeader(reader);

        if (reader.IsError)
        {
            return false;
        }

        // Read deleted elements
        if (header.NumDeletes > 0)
        {
            for (var i = 0; i < header.NumDeletes; ++i)
            {
                var elementIndex = reader.ReadInt32();
                session.DeltaUpdate.Deleted = true;
                session.DeltaUpdate.ElementIndex = elementIndex;
                session.DeltaUpdate.Export = null;
                session.DeltaUpdate.ChannelIndex = channelIndex;

                OnNetDeltaRead(session, channelIndex, session.DeltaUpdate);
            }
        }

        // Read Changed/New elements
        for (var i = 0; i < header.NumChanged; ++i)
        {
            var elementIndex = reader.ReadInt32();

            // https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/DataReplication.cpp#L896
            ReceiveProperties(reader, group, channelIndex, out var export, session, !enablePropertyChecksum, netDeltaUpdate: true);

            session.DeltaUpdate.Deleted = true;
            session.DeltaUpdate.ElementIndex = elementIndex;
            session.DeltaUpdate.Export = export;
            session.DeltaUpdate.ChannelIndex = channelIndex;
            OnNetDeltaRead(session, channelIndex, session.DeltaUpdate);
        }

        return true;
    }

    /// <summary>
    ///  https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L2895
    ///  https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L2971
    ///  https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/RepLayout.cpp#L3022
    /// </summary>
    protected internal virtual bool ReceiveProperties(FBitArchive archive, NetFieldExportGroup group, uint channelIndex, [NotNullWhen(returnValue: true)] out INetFieldExportGroup? exportGroup, bool enablePropertyChecksum = true, bool netDeltaUpdate = false)
        => ReceiveProperties(archive, group, channelIndex, out exportGroup, DefaultSession, enablePropertyChecksum, netDeltaUpdate);

    protected internal virtual bool ReceiveProperties(FBitArchive archive, NetFieldExportGroup group, uint channelIndex, [NotNullWhen(returnValue: true)] out INetFieldExportGroup? exportGroup, ReplayParseSession session, bool enablePropertyChecksum = true, bool netDeltaUpdate = false)
        => ReceivePropertiesCore(archive, group, channelIndex, out exportGroup, session, enablePropertyChecksum, netDeltaUpdate);

    private bool ReceivePropertiesCore(FBitArchive archive, NetFieldExportGroup group, uint channelIndex, [NotNullWhen(returnValue: true)] out INetFieldExportGroup? exportGroup, ReplayParseSession session, bool enablePropertyChecksum = true, bool netDeltaUpdate = false)
    {
        exportGroup = default;

        if (group.GroupId == -2)
        {
            return false;
        }

        var channel = session.Channels[channelIndex];
        if (channel is null)
        {
            _logger?.LogError("No channel found for {ChannelIndex}", channelIndex);
            return false;
        }

        var isFirstLookup = group.GroupId == -1;
        if (isFirstLookup && channel.IsIgnoringGroup(group.PathName))
        {
            _logger?.LogInformation("Ignoring channel for type {GroupPath}", group.PathName);
            return false;
        }

        NetFieldTypeRegistry.NetFieldGroupInfo? resolvedGroupInfo = null;
        List<NetFieldTypeRegistry.NetFieldInfo>? resolvedChangedProps = null;
        var netParser = session.NetFieldParser as NetFieldParser;
        var created = netParser is not null
            ? netParser.TryCreateType(group, out exportGroup, out resolvedGroupInfo, out resolvedChangedProps)
            : (exportGroup = session.NetFieldParser.CreateType(group)) is not null;

        if (!created || exportGroup is null)
        {
            if (isFirstLookup)
            {
                _logger?.LogInformation("Not reading type {GroupPath}", group.PathName);
                channel.IgnoreGroup(group.PathName);

#if DEBUG
                Debug("not-reading-groups", group.PathName);
                foreach (var field in group.NetFieldExports)
                {
                    if (field == null)
                    {
                        continue;
                    }

                    Debug("not-reading-groups", $"\t\t{field.Name}");
                }
#endif
            }
            else
            {
                _logger?.LogWarning("Couldnt create export group of type {GroupPath}", group.PathName);
            }

            return false;
        }

        var directReader = archive as NetBitReader;
        if (enablePropertyChecksum)
        {
            _ = directReader is not null ? directReader.ReadBit() : archive.ReadBit();
        }

        _logger?.LogDebug("ReceiveProperties: group {GroupPath}", group.PathName);

        var hasdata = false;
        if (directReader is not null && netParser is not null)
        {
            return ReceivePropertiesDirectCore(
                directReader,
                netParser,
                group,
                exportGroup,
                resolvedGroupInfo!,
                resolvedChangedProps!,
                channelIndex,
                session,
                netDeltaUpdate);
        }

        while (true)
        {
            var handle = directReader is not null ? directReader.ReadIntPacked() : archive.ReadIntPacked();

            if (handle == 0)
            {
                // We're done
                break;
            }

            // We purposely add 1 on save, so we can reserve 0 for "done"
            handle--;

            if (!group.IsValidIndex(handle))
            {
                _logger?.LogWarning("NetFieldExports length for group {pathname} ({length}) < handle ({handle})", group.PathName, group?.NetFieldExportsLength, handle);
                return false;
            }

            var export = group.NetFieldExports[handle];
            var numBits = directReader is not null ? directReader.ReadIntPacked() : archive.ReadIntPacked();

            if (numBits == 0)
            {
                continue;
            }

            if (export is null)
            {
                _logger?.LogWarning("Couldnt find handle {handle} for group {pathname}, numbits is {numBits}", handle, group.PathName, numBits);
                if (directReader is not null)
                {
                    directReader.SkipBits((int)numBits);
                }
                else
                {
                    archive.SkipBits(numBits);
                }
                continue;
            }

            if (export.Incompatible)
            {
                _logger?.LogDebug("Incompatible export {name} for group {pathName}, numbits is {numBits}", export.Name, group.PathName, numBits);
                if (directReader is not null)
                {
                    directReader.SkipBits((int)numBits);
                }
                else
                {
                    archive.SkipBits(numBits);
                }
                // We've already warned that this property doesn't load anymore
                continue;
            }

            hasdata = true;
            if (directReader is not null)
            {
                var propBits = (int)numBits;
                if (propBits < 0 || !directReader.CanRead(propBits))
                {
                    continue;
                }

#if DEBUG
                var propStartPos = directReader.Position;
#endif
                directReader.SetTempEnd(propBits, FBitArchiveEndIndex.RECEIVE_PROPERTIES);
                try
                {
                    var readOk = session.NetFieldParser.ReadField(exportGroup, export, handle, group, directReader);

                    var isError = directReader.IsError;
                    var bitsLeft = isError ? 0 : directReader.GetBitsLeft();
                    directReader.RestoreTempEnd(FBitArchiveEndIndex.RECEIVE_PROPERTIES);

                    if (!readOk)
                    {
                        export.Incompatible = true;
                    }
                    else if (isError)
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) caused error when reading (bits: {numBits})", export.Name, handle, group.PathName, numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) caused error when reading (bits: {numBits}, group: {group.PathName})");
#endif
                    }
                    else if (bitsLeft > 0)
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) didnt read proper number of bits: {numBitsLeft} out of {numBits}", export.Name, handle, group.PathName, propBits - bitsLeft, numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) didnt read proper number of bits: {propBits - bitsLeft} out of {numBits}");
#endif
                    }
                }
                catch (Exception ex)
                {
                    directReader.RestoreTempEnd(FBitArchiveEndIndex.RECEIVE_PROPERTIES);
                    _logger?.LogError(ex, "NetFieldParser exception for property: {PropertyName}, path: {GroupPath}", export.Name, group.PathName);
#if DEBUG
                    Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}, bits: {numBits}) threw exception {ex.Message}");
#endif
                }
                continue;
            }

            try
            {
                {
                    session.CmdReader.FillBitsFrom(archive, (int)numBits);
                    if (!session.NetFieldParser.ReadField(exportGroup, export, handle, group, session.CmdReader))
                    {
                        // Set field incompatible since we couldnt (or didnt want to) parse it.
                        export.Incompatible = true;
                    }

                    if (session.CmdReader.IsError)
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) caused error when reading (bits: {numBits})", export.Name, handle, group.PathName, numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) caused error when reading (bits: {numBits}, group: {group.PathName})");
                        session.CmdReader.Reset();
                        Debug($"cmd-{export.Name}-{numBits}", "cmds", session.CmdReader.ReadBits(session.CmdReader.GetBitsLeft()));
#endif
                        continue;
                    }

                    if (!session.CmdReader.AtEnd())
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) didnt read proper number of bits: {numBitsLeft} out of {numBits}", export.Name, handle, group.PathName, (session.CmdReader.LastBit - session.CmdReader.GetBitsLeft()), numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) didnt read proper number of bits: {(session.CmdReader.LastBit - session.CmdReader.GetBitsLeft())} out of {numBits}");
                        session.CmdReader.Reset();
                        Debug($"cmd-{export.Name}-{numBits}", "cmds", session.CmdReader.ReadBits(session.CmdReader.GetBitsLeft()));
#endif
                        continue;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "NetFieldParser exception for property: {PropertyName}, path: {GroupPath}", export.Name, group.PathName);
#if DEBUG
                Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}, bits: {numBits}) threw exception {ex.Message}");
#endif
            }
        }

        if (!netDeltaUpdate && hasdata)
        {
            OnExportRead(session, channelIndex, exportGroup);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool ReceivePropertiesDirectCore(
        NetBitReader directReader,
        NetFieldParser netParser,
        NetFieldExportGroup group,
        INetFieldExportGroup exportGroup,
        NetFieldTypeRegistry.NetFieldGroupInfo resolvedGroupInfo,
        List<NetFieldTypeRegistry.NetFieldInfo> resolvedChangedProps,
        uint channelIndex,
        ReplayParseSession session,
        bool netDeltaUpdate)
    {
        var hasdata = false;
        var inProp = false;
        var propSavedLastBit = 0;
        NetFieldExport? activeExport = null;
        uint activeHandle = 0;
        uint activeNumBits = 0;
        var exports = group.NetFieldExports;
        var exportLen = group.NetFieldExportsLength;
        var registry = netParser.TypeRegistry;

        while (true)
        {
            try
            {
                while (true)
                {
                    var handle = directReader.ReadIntPacked();
                    if (handle == 0)
                    {
                        break;
                    }

                    handle--;
                    activeHandle = handle;

                    if (handle >= exportLen)
                    {
                        _logger?.LogWarning("NetFieldExports length for group {pathname} ({length}) < handle ({handle})", group.PathName, exportLen, handle);
                        return false;
                    }

                    var export = exports[handle];
                    activeExport = export;
                    var numBits = directReader.ReadIntPacked();
                    activeNumBits = numBits;

                    if (numBits == 0)
                    {
                        continue;
                    }

                    if (export is null)
                    {
                        _logger?.LogWarning("Couldnt find handle {handle} for group {pathname}, numbits is {numBits}", handle, group.PathName, numBits);
                        directReader.SkipBits((int)numBits);
                        continue;
                    }

                    if (export.Incompatible)
                    {
                        _logger?.LogDebug("Incompatible export {name} for group {pathName}, numbits is {numBits}", export.Name, group.PathName, numBits);
                        directReader.SkipBits((int)numBits);
                        continue;
                    }

                    hasdata = true;
                    var propBits = (int)numBits;
                    if (propBits < 0 || !directReader.CanRead(propBits))
                    {
                        continue;
                    }

                    inProp = true;
                    propSavedLastBit = directReader.SetReceivePropsTempEnd(propBits);

                    var netFieldInfo = ReferenceEquals(export.CachedRegistry, registry) && export.Handle == handle
                        ? export.CachedFieldInfo
                        : netParser.ResolveFieldInfo(export, handle, resolvedGroupInfo);
                    bool readOk;
                    if (netFieldInfo is null)
                    {
                        readOk = false;
                    }
                    else if (netFieldInfo.ReadAndSet is { } readAndSet)
                    {
                        if (readAndSet(exportGroup, directReader))
                        {
                            resolvedChangedProps.Add(netFieldInfo);
                        }

                        readOk = true;
                    }
                    else
                    {
                        netParser.SetTypeDirect(exportGroup, netFieldInfo, resolvedGroupInfo, group, directReader);
                        readOk = true;
                    }

                    directReader.RestoreReceivePropsTempEnd(propSavedLastBit, out var isError, out var bitsLeft);
                    inProp = false;

                    if (!readOk)
                    {
                        export.Incompatible = true;
                    }
                    else if (isError)
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) caused error when reading (bits: {numBits})", export.Name, handle, group.PathName, numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) caused error when reading (bits: {numBits}, group: {group.PathName})");
#endif
                    }
                    else if (bitsLeft > 0)
                    {
                        _logger?.LogWarning("Property {name} (handle: {handle}, path: {pathName}) didnt read proper number of bits: {numBitsLeft} out of {numBits}", export.Name, handle, group.PathName, propBits - bitsLeft, numBits);
                        export.Incompatible = true;
#if DEBUG
                        Debug("failed-properties", $"Property {export.Name} (handle: {handle}, path: {group.PathName}) didnt read proper number of bits: {propBits - bitsLeft} out of {numBits}");
#endif
                    }
                }

                break;
            }
            catch (Exception ex)
            {
                if (inProp)
                {
                    directReader.RestoreReceivePropsTempEnd(propSavedLastBit, out _, out _);
                    inProp = false;
                }

                _logger?.LogError(ex, "NetFieldParser exception for property: {PropertyName}, path: {GroupPath}", activeExport?.Name, group.PathName);
#if DEBUG
                Debug("failed-properties", $"Property {activeExport?.Name} (handle: {activeHandle}, path: {group.PathName}, bits: {activeNumBits}) threw exception {ex.Message}");
#endif
            }
        }

        if (!netDeltaUpdate && hasdata)
        {
            OnExportRead(session, channelIndex, exportGroup);
        }

        return true;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L3579
    /// </summary>
    protected internal virtual bool ReadFieldHeaderAndPayload(FBitArchive archive, NetFieldExportGroup group, out NetFieldExport? outField, [NotNullWhen(returnValue: true)] out uint? payload)
    {
        if (archive is NetBitReader directArchive)
        {
            return ReadFieldHeaderAndPayloadCore(directArchive, group, out outField, out payload);
        }

        if (archive.AtEnd())
        {
            payload = null;
            outField = null;
            return false;
        }

        // const int32 NetFieldExportHandle = Bunch.ReadInt(FMath::Max(NetFieldExportGroup->NetFieldExports.Num(), 2));
        var netFieldExportHandle = archive.ReadSerializedInt(Math.Max((int)group.NetFieldExportsLength, 2));
        if (archive.IsError)
        {
            payload = null;
            outField = null;
            _logger?.LogWarning("ReadFieldHeaderAndPayload: Error reading NetFieldExportHandle.");
            return false;
        }

        // const FNetFieldExport& NetFieldExport = NetFieldExportGroup->NetFieldExports[NetFieldExportHandle];
        outField = group.NetFieldExports[(int)netFieldExportHandle];

        payload = archive.ReadIntPacked();
        if (archive.IsError)
        {
            payload = null;
            outField = null;
            _logger?.LogWarning("ReadFieldHeaderAndPayload: Error reading numbits.");
            return false;
        }

        if (!archive.CanRead((int)payload))
        {
            payload = null;
            return false;
        }

        // More to read
        return true;
    }

    private bool ReadFieldHeaderAndPayloadCore(NetBitReader archive, NetFieldExportGroup group, out NetFieldExport? outField, [NotNullWhen(returnValue: true)] out uint? payload)
    {
        if (archive.AtEnd())
        {
            payload = null;
            outField = null;
            return false;
        }

        var netFieldExportHandle = archive.ReadSerializedInt(Math.Max((int)group.NetFieldExportsLength, 2));
        if (archive.IsError)
        {
            payload = null;
            outField = null;
            _logger?.LogWarning("ReadFieldHeaderAndPayload: Error reading NetFieldExportHandle.");
            return false;
        }

        outField = group.NetFieldExports[(int)netFieldExportHandle];

        payload = archive.ReadIntPacked();
        if (archive.IsError)
        {
            payload = null;
            outField = null;
            _logger?.LogWarning("ReadFieldHeaderAndPayload: Error reading numbits.");
            return false;
        }

        if (!archive.CanRead((int)payload))
        {
            payload = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L3391
    /// </summary>
    protected internal virtual uint? ReadContentBlockPayload(DataBunch bunch, out bool bObjectDeleted, out bool bOutHasRepLayout, out uint? payload)
        => ReadContentBlockPayload(bunch, out bObjectDeleted, out bOutHasRepLayout, out payload, DefaultSession);

    protected internal virtual uint? ReadContentBlockPayload(DataBunch bunch, out bool bObjectDeleted, out bool bOutHasRepLayout, out uint? payload, ReplayParseSession session)
    {
        // Read the content block header and payload
        var repObject = ReadContentBlockHeader(bunch, out bOutHasRepLayout, out bObjectDeleted, session);
        payload = null;

        if (bObjectDeleted)
        {
            // Nothing else in this block, continue on
            return repObject;
        }

        payload = bunch.Archive.ReadIntPacked();
        return repObject;
    }

    private uint? ReadContentBlockPayloadCore(DataBunch bunch, NetBitReader directArchive, out bool bObjectDeleted, out bool bOutHasRepLayout, out uint? payload, ReplayParseSession session)
    {
        if (directArchive.TryReadContentBlockActorFast(out bOutHasRepLayout, out var fastPayload))
        {
            bObjectDeleted = false;
            payload = fastPayload;
            var actorChannel = bunch.Channel ??= session.Channels[bunch.ChIndex];
            return actorChannel?.ArchetypeId ?? actorChannel?.ActorId;
        }

        var repObject = ReadContentBlockHeaderCore(bunch, directArchive, out bOutHasRepLayout, out bObjectDeleted, session);
        payload = null;

        if (bObjectDeleted)
        {
            return repObject;
        }

        payload = directArchive.ReadIntPacked();
        return repObject;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataChannel.cpp#L3175
    /// </summary>
    protected internal virtual uint? ReadContentBlockHeader(DataBunch bunch, out bool bOutHasRepLayout, out bool bObjectDeleted)
        => ReadContentBlockHeader(bunch, out bOutHasRepLayout, out bObjectDeleted, DefaultSession);

    protected internal virtual uint? ReadContentBlockHeader(DataBunch bunch, out bool bOutHasRepLayout, out bool bObjectDeleted, ReplayParseSession session)
        => ReadContentBlockHeaderCore(bunch, bunch.Archive as NetBitReader, out bOutHasRepLayout, out bObjectDeleted, session);

    private uint? ReadContentBlockHeaderCore(DataBunch bunch, NetBitReader? directArchive, out bool bOutHasRepLayout, out bool bObjectDeleted, ReplayParseSession session)
    {
        bObjectDeleted = false;
        var archive = (FBitArchive?)directArchive ?? bunch.Archive;
        bOutHasRepLayout = directArchive is not null ? directArchive.ReadBit() : archive.ReadBit();
        var bIsActor = directArchive is not null ? directArchive.ReadBit() : archive.ReadBit();
        if (bIsActor)
        {
            // If this is for the actor on the channel, we don't need to read anything else
            var actorChannel = bunch.Channel ??= session.Channels[bunch.ChIndex];
            return actorChannel?.ArchetypeId ?? actorChannel?.ActorId;
        }

        // We need to handle a sub-object
        // Manually serialize the object so that we can get the NetGUID (in order to assign it if we spawn the object here)
        var netGuidValue = ReadInternalLoadObjectValue(archive, false, session);

        var bStablyNamed = directArchive is not null ? directArchive.ReadBit() : archive.ReadBit();
        if (bStablyNamed)
        {
            // If this is a stably named sub-object, we shouldn't need to create it. Don't raise a bunch error though because this may happen while a level is streaming out.
            return netGuidValue;
        }

        var bDeleteSubObject = false;
        var bSerializeClass = true;

        if (archive.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_SUBOBJECT_DESTROY_FLAG)
        {
            var bIsDestroyMessage = directArchive is not null ? directArchive.ReadBit() : archive.ReadBit();
            if (bIsDestroyMessage)
            {
                bDeleteSubObject = true;
                bSerializeClass = false;

                _ = directArchive is not null ? directArchive.ReadByte() : archive.ReadByte();
            }
        }

        uint classNetGuidValue = 0;
        if (bSerializeClass)
        {
            // Serialize the class in case we have to spawn it.
            classNetGuidValue = ReadInternalLoadObjectValue(archive, false, session);

            bDeleteSubObject = classNetGuidValue == 0;
        }

        if (bDeleteSubObject)
        {
            bObjectDeleted = true;
            return null;
        }

        if (archive.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_SUBOBJECT_OUTER_CHAIN)
        {
            var bActorIsOuter = directArchive is not null
                ? (directArchive.AtEnd() || directArchive.ReadBit())
                : (archive.AtEnd() || archive.ReadBit());
            if (!bActorIsOuter)
            {
                // outerobject
                ReadInternalLoadObjectValue(archive, false, session);
            }
        }

        return classNetGuidValue;
    }

    private void ReceivedRawPacketDirect(byte[] array, int offset, int length, ReplayParseSession session)
    {
        var lastByte = array[offset + length - 1];
        if (lastByte != 0)
        {
            var bitSize = (length * 8) - 1 - (System.Numerics.BitOperations.LeadingZeroCount((uint)lastByte) - 24);
            session.PacketReader.FillBufferDirect(array, offset, length, bitSize);
            try
            {
                if (_useDirectPacketPipeline)
                {
                    ReceivedPacketCore(session.PacketReader, session);
                }
                else
                {
                    ReceivedPacket(session.PacketReader, session);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ReceivedPacket failed, index: {PacketIndex}", session.PacketIndex);
            }
        }
        else
        {
            _logger?.LogError("Malformed packet: Received packet with 0's in last byte of packet, index: {PacketIndex}", session.PacketIndex);
            throw new MalformedPacketException("Malformed packet: Received packet with 0's in last byte of packet");
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#L1007
    /// </summary>
    protected internal virtual void ReceivedRawPacket(ReadOnlyMemory<byte> packet) => ReceivedRawPacket(packet, DefaultSession);

    protected internal virtual void ReceivedRawPacket(ReadOnlyMemory<byte> packet, ReplayParseSession session)
    {
        var span = packet.Span;
        var lastByte = span[^1];

        if (lastByte != 0)
        {
            var bitSize = (packet.Length * 8) - 1 - (System.Numerics.BitOperations.LeadingZeroCount((uint)lastByte) - 24);

            session.PacketReader.FillBuffer(packet, bitSize);
            try
            {
                ReceivedPacket(session.PacketReader, session);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ReceivedPacket failed, index: {PacketIndex}", session.PacketIndex);
            }
        }
        else
        {
            _logger?.LogError("Malformed packet: Received packet with 0's in last byte of packet, index: {PacketIndex}", session.PacketIndex);
            throw new MalformedPacketException("Malformed packet: Received packet with 0's in last byte of packet");
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#L1007
    /// </summary>
    protected internal virtual void ReceivedRawPacket(ReadOnlySpan<byte> packet) => ReceivedRawPacket(packet, DefaultSession);

    protected internal virtual void ReceivedRawPacket(ReadOnlySpan<byte> packet, ReplayParseSession session)
    {
        var lastByte = packet[^1];

        if (lastByte != 0)
        {
            var bitSize = (packet.Length * 8) - 1 - (System.Numerics.BitOperations.LeadingZeroCount((uint)lastByte) - 24);

            session.PacketReader.FillBuffer(packet, bitSize);
            try
            {
                ReceivedPacket(session.PacketReader, session);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "ReceivedPacket failed, index: {PacketIndex}", session.PacketIndex);
            }
        }
        else
        {
            _logger?.LogError("Malformed packet: Received packet with 0's in last byte of packet, index: {PacketIndex}", session.PacketIndex);
            throw new MalformedPacketException("Malformed packet: Received packet with 0's in last byte of packet");
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L3352
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#L1525
    /// </summary>
    protected internal virtual void ReceivedPacket(FBitArchive bitReader) => ReceivedPacket(bitReader, DefaultSession);

    protected internal virtual void ReceivedPacket(FBitArchive bitReader, ReplayParseSession session)
    {
        if (bitReader is NetBitReader directReader)
        {
            ReceivedPacketCore(directReader, session);
            return;
        }

        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L5101
        // InternalAck always true!

        // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/NetConnection.cpp#1549
        session.InPacketId++;

        // We want to be able to read replays that do not support export extentions.
        bool bHasPartialCustomExportsFinalBit = !(bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.CustomExports);

        //var rejectedChannels = new Dictionary<uint, uint>();
        while (!bitReader.AtEnd())
        {
            // For demo backwards compatibility, old replays still have this bit
            if (bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_ACKS_INCLUDED_IN_HEADER)
            {
                // isAckDummy
                bitReader.ReadBit();
            }

            // FInBunch
            // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DataBunch.cpp#L18
            // https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Public/Net/DataBunch.h#L168
            var bunch = session.CurrentBunch;

            var bControl = bitReader.ReadBit();
            bunch.PacketId = session.InPacketId;
            bunch.bOpen = bControl && bitReader.ReadBit();
            bunch.bClose = bControl && bitReader.ReadBit();

            if (bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_CHANNEL_CLOSE_REASON)
            {
                bunch.bDormant = bunch.bClose && bitReader.ReadBit();
                bunch.CloseReason = bunch.bDormant ? ChannelCloseReason.Dormancy : ChannelCloseReason.Destroyed;
            }
            else
            {
                bunch.CloseReason = bunch.bClose ? (ChannelCloseReason)bitReader.ReadSerializedInt((int)ChannelCloseReason.MAX) : ChannelCloseReason.Destroyed;
                bunch.bDormant = bunch.CloseReason == ChannelCloseReason.Dormancy;
            }

            bunch.bIsReplicationPaused = bitReader.ReadBit();
            bunch.bReliable = bitReader.ReadBit();

            if (bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_MAX_ACTOR_CHANNELS_CUSTOMIZATION)
            {
                bunch.ChIndex = bitReader.ReadSerializedInt(OLD_MAX_ACTOR_CHANNELS);
            }
            else
            {
                bunch.ChIndex = bitReader.ReadIntPacked();
            }

            bunch.bHasPackageMapExports = bitReader.ReadBit();
            bunch.bHasMustBeMappedGUIDs = bitReader.ReadBit();
            bunch.bPartial = bitReader.ReadBit();

            if (bunch.bReliable)
            {
                // We can derive the sequence for 100% reliable connections
                bunch.ChSequence = session.InReliable + 1;
            }
            else if (bunch.bPartial)
            {
                // If this is an unreliable partial bunch, we simply use packet sequence since we already have it
                bunch.ChSequence = session.InPacketId;
            }
            else
            {
                bunch.ChSequence = 0;
            }

            if (!bunch.bPartial)
            {
                bunch.bPartialInitial = false;
                bunch.bHasPartialCustomExportsFinalBit = false;
                bunch.bPartialFinal = false;
            }
            else
            {
                bunch.bPartialInitial = bitReader.ReadBit();
                bunch.bHasPartialCustomExportsFinalBit = bHasPartialCustomExportsFinalBit && bitReader.ReadBit();
                bunch.bPartialFinal = bitReader.ReadBit();
            }

            var chType = ChannelType.None;
            var chName = ChannelName.None;

            if (bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES)
            {
                var type = bitReader.ReadSerializedInt((int)ChannelType.MAX);
                //    chType = (bunch.bReliable || bunch.bOpen) ? (ChannelType)type : ChannelType.None;

                //    chName = chType switch
                //    {
                //        ChannelType.Actor => ChannelName.Actor,
                //        ChannelType.Control => ChannelName.Control,
                //        ChannelType.Voice => ChannelName.Voice,
                //        _ => ChannelName.None
                //    };
            }
            else
            {
                if (bunch.bReliable || bunch.bOpen)
                {
                    bitReader.ReadFName();
                    //Enum.TryParse(bitReader.ReadFName(), out chName);
                    //chType = chName switch
                    //{
                    //    ChannelName.Actor => ChannelType.Actor,
                    //    ChannelName.Control => ChannelType.Control,
                    //    ChannelName.Voice => ChannelType.Voice,
                    //    _ => ChannelType.None
                    //};
                }
            }
#pragma warning disable CS0618 // Required for pre-HISTORY_CHANNEL_NAMES compatibility
            bunch.ChType = chType;
#pragma warning restore CS0618
            bunch.ChName = chName;

            // UChannel* Channel = Channels[Bunch.ChIndex];
            var channel = session.Channels[bunch.ChIndex] != null;

            // If there's an existing channel and the bunch specified it's channel type, make sure they match.
            // Channel && (Bunch.ChName != NAME_None) && (Bunch.ChName != Channel->ChName)

            var bunchDataBits = bitReader.ReadBitsToInt(14);

            if (bunch.bPartial)
            {
                var requiredBytes = (bunchDataBits + 7) >> 3;
                if (session.PartialChunkBuffer.Length < requiredBytes)
                {
                    session.PartialChunkBuffer = new byte[Math.Max(requiredBytes, session.PartialChunkBuffer.Length * 2)];
                }

                bitReader.ReadBits(session.PartialChunkBuffer, bunchDataBits);
                session.PartialChunkReader.FillBufferDirect(session.PartialChunkBuffer, 0, requiredBytes, bunchDataBits);
                session.PartialChunkReader.EngineNetworkVersion = bitReader.EngineNetworkVersion;
                session.PartialChunkReader.NetworkVersion = bitReader.NetworkVersion;
                session.PartialChunkReader.ReplayHeaderFlags = bitReader.ReplayHeaderFlags;
                session.PartialChunkReader.NetworkReplayVersion = bitReader.NetworkReplayVersion;
                bunch.Archive = session.PartialChunkReader;
            }
            else
            {
                bitReader.SetTempEnd(bunchDataBits, FBitArchiveEndIndex.BUNCH);
                bunch.Archive = bitReader;
            }

            if (bitReader.IsError)
            {
                _logger?.LogWarning("ReceivedPacket: bunch ({bunchDataBits} bits) overflows packet {packetIndex}, aborting packet.", bunchDataBits, session.PacketIndex);
                break;
            }

            session.BunchIndex++;

            if (bunch.bHasPackageMapExports)
            {
                ReceiveNetGUIDBunch(bunch.Archive, session);
            }

            // We're on a 100% reliable connection and we are rolling back some data.
            // In that case, we can generally ignore these bunches.
            // if (InternalAck && Channel && bIgnoreAlreadyOpenedChannels)
            // bIgnoreAlreadyOpenedChannels always true?  https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Engine/Private/DemoNetDriver.cpp#L4393
            //if (channel && false)
            //{
            //    var bNewlyOpenedActorChannel = bunch.bOpen && (bunch.ChName == ChannelName.Actor) && (!bunch.bPartial || bunch.bPartialInitial);
            //    if (bNewlyOpenedActorChannel)
            //    {
            //        // GetActorGUIDFromOpenBunch(Bunch);
            //        if (bunch.bHasMustBeMappedGUIDs)
            //        {
            //            var numMustBeMappedGUIDs = bunch.Archive.ReadUInt16();
            //            for (var i = 0; i < numMustBeMappedGUIDs; i++)
            //            {
            //                // FNetworkGUID NetGUID
            //                var guid = bunch.Archive.ReadIntPacked();
            //            }
            //        }

            //        //FNetworkGUID ActorGUID;
            //        var actorGuid = bunch.Archive.ReadIntPacked();
            //        IgnoringChannels[bunch.ChIndex] = actorGuid;
            //    }

            //    if (IgnoringChannels[bunch.ChIndex] != null)
            //    {
            //        if (bunch.bClose && (!bunch.bPartial || bunch.bPartialFinal))
            //        {
            //            //FNetworkGUID ActorGUID = IgnoringChannels.FindAndRemoveChecked(Bunch.ChIndex);
            //            IgnoringChannels[bunch.ChIndex] = null;
            //        }

            //        continue;
            //    }
            //}

            //// Ignore if reliable packet has already been processed.
            //if (bunch.bReliable && bunch.ChSequence <= InReliable)
            //{
            //    continue;
            //}

            //// If opening the channel with an unreliable packet, check that it is "bNetTemporary", otherwise discard it
            //if (!channel && !bunch.bReliable)
            //{
            //    if (!(bunch.bOpen && (bunch.bClose || bunch.bPartial)))
            //    {
            //        continue;
            //    }
            //}

            // Create channel if necessary
            if (!channel)
            {
                //if (rejectedChannels.ContainsKey(bunch.ChIndex))
                //{
                //    _logger?.LogDebug($"Ignoring Bunch for ChIndex {bunch.ChIndex}, as the channel was already rejected while processing this packet.");
                //    continue;
                //}

                //if (!Driver->IsKnownChannelName(Bunch.ChName))
                //{
                //    CLOSE_CONNECTION_DUE_TO_SECURITY_VIOLATION
                //}

                // Reliable (either open or later), so create new channel.
                var newChannel = new UChannel()
                {
                    //ChannelName = bunch.ChName,
                    //ChannelType = bunch.ChType,
                    ChannelIndex = bunch.ChIndex,
                };

                session.Channels[bunch.ChIndex] = newChannel;

                // Notify the server of the new channel.
                // if( !Driver->Notify->NotifyAcceptingChannel( Channel ) ) { continue; }
            }

            try
            {
                // Dispatch the raw, unsequenced bunch to the channel
                ReceivedRawBunch(bunch, session);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "failed ReceivedRawBunch, index: {BunchIndex}", session.BunchIndex);
            }
            finally
            {
                if (!bunch.bPartial)
                {
                    bitReader.RestoreTempEnd(FBitArchiveEndIndex.BUNCH);
                }
            }
        }

        if (!bitReader.AtEnd())
        {
            _logger?.LogWarning("Packet {PacketIndex} not fully read...", session.PacketIndex);
        }
    }

    private void ReceivedPacketCore(NetBitReader bitReader, ReplayParseSession session)
    {
        session.InPacketId++;

        bool bHasPartialCustomExportsFinalBit = !(bitReader.EngineNetworkVersion < EngineNetworkVersionHistory.CustomExports);
        var hasAcksIncluded = bitReader.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_ACKS_INCLUDED_IN_HEADER;
        var hasCloseReason = bitReader.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_CHANNEL_CLOSE_REASON;
        var hasMaxActorChannels = bitReader.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_MAX_ACTOR_CHANNELS_CUSTOMIZATION;
        var hasChannelNames = bitReader.EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_CHANNEL_NAMES;

        var inBunch = false;
        while (!bitReader.AtEnd())
        {
            try
            {
                while (!bitReader.AtEnd())
                {
            if (!hasAcksIncluded)
            {
                bitReader.ReadBit();
            }

            var bunch = session.CurrentBunch;
            bunch.PacketId = session.InPacketId;

            if (hasAcksIncluded && hasCloseReason && bitReader.TryReadThreeBitsFast(out var hdrBits))
            {
                if ((hdrBits & 1u) == 0)
                {
                    bunch.bOpen = false;
                    bunch.bClose = false;
                    bunch.bDormant = false;
                    bunch.CloseReason = ChannelCloseReason.Destroyed;
                    bunch.bIsReplicationPaused = (hdrBits & 2u) != 0;
                    bunch.bReliable = (hdrBits & 4u) != 0;
                }
                else
                {
                    bunch.bOpen = (hdrBits & 2u) != 0;
                    bunch.bClose = (hdrBits & 4u) != 0;
                    bunch.CloseReason = bunch.bClose ? (ChannelCloseReason)bitReader.ReadSerializedInt((int)ChannelCloseReason.MAX) : ChannelCloseReason.Destroyed;
                    bunch.bDormant = bunch.CloseReason == ChannelCloseReason.Dormancy;
                    bunch.bIsReplicationPaused = bitReader.ReadBit();
                    bunch.bReliable = bitReader.ReadBit();
                }
            }
            else
            {
                var bControl = bitReader.ReadBit();
                bunch.bOpen = bControl && bitReader.ReadBit();
                bunch.bClose = bControl && bitReader.ReadBit();

                if (!hasCloseReason)
                {
                    bunch.bDormant = bunch.bClose && bitReader.ReadBit();
                    bunch.CloseReason = bunch.bDormant ? ChannelCloseReason.Dormancy : ChannelCloseReason.Destroyed;
                }
                else
                {
                    bunch.CloseReason = bunch.bClose ? (ChannelCloseReason)bitReader.ReadSerializedInt((int)ChannelCloseReason.MAX) : ChannelCloseReason.Destroyed;
                    bunch.bDormant = bunch.CloseReason == ChannelCloseReason.Dormancy;
                }

                bunch.bIsReplicationPaused = bitReader.ReadBit();
                bunch.bReliable = bitReader.ReadBit();
            }

            bunch.ChIndex = !hasMaxActorChannels
                ? bitReader.ReadSerializedInt(OLD_MAX_ACTOR_CHANNELS)
                : bitReader.ReadIntPacked();

            if (bitReader.TryReadThreeBitsFast(out var flags3))
            {
                bunch.bHasPackageMapExports = (flags3 & 1u) != 0;
                bunch.bHasMustBeMappedGUIDs = (flags3 & 2u) != 0;
                bunch.bPartial = (flags3 & 4u) != 0;
            }
            else
            {
                bunch.bHasPackageMapExports = bitReader.ReadBit();
                bunch.bHasMustBeMappedGUIDs = bitReader.ReadBit();
                bunch.bPartial = bitReader.ReadBit();
            }

            if (bunch.bReliable)
            {
                bunch.ChSequence = session.InReliable + 1;
            }
            else if (bunch.bPartial)
            {
                bunch.ChSequence = session.InPacketId;
            }
            else
            {
                bunch.ChSequence = 0;
            }

            if (!bunch.bPartial)
            {
                bunch.bPartialInitial = false;
                bunch.bHasPartialCustomExportsFinalBit = false;
                bunch.bPartialFinal = false;
            }
            else
            {
                bunch.bPartialInitial = bitReader.ReadBit();
                bunch.bHasPartialCustomExportsFinalBit = bHasPartialCustomExportsFinalBit && bitReader.ReadBit();
                bunch.bPartialFinal = bitReader.ReadBit();
            }

            if (!hasChannelNames)
            {
                _ = bitReader.ReadSerializedInt((int)ChannelType.MAX);
            }
            else if (bunch.bReliable || bunch.bOpen)
            {
                bitReader.SkipFName();
            }
#pragma warning disable CS0618
            bunch.ChType = ChannelType.None;
#pragma warning restore CS0618
            bunch.ChName = ChannelName.None;

            var channel = session.Channels[bunch.ChIndex];
            var bunchDataBits = bitReader.ReadBitsToInt(14);

            if (bunch.bPartial)
            {
                var requiredBytes = (bunchDataBits + 7) >> 3;
                if (session.PartialChunkBuffer.Length < requiredBytes)
                {
                    session.PartialChunkBuffer = new byte[Math.Max(requiredBytes, session.PartialChunkBuffer.Length * 2)];
                }

                bitReader.ReadBits(session.PartialChunkBuffer, bunchDataBits);
                session.PartialChunkReader.FillBufferDirect(session.PartialChunkBuffer, 0, requiredBytes, bunchDataBits);
                session.PartialChunkReader.EngineNetworkVersion = bitReader.EngineNetworkVersion;
                session.PartialChunkReader.NetworkVersion = bitReader.NetworkVersion;
                session.PartialChunkReader.ReplayHeaderFlags = bitReader.ReplayHeaderFlags;
                session.PartialChunkReader.NetworkReplayVersion = bitReader.NetworkReplayVersion;
                bunch.Archive = session.PartialChunkReader;
            }
            else
            {
                bitReader.SetTempEnd(bunchDataBits, FBitArchiveEndIndex.BUNCH);
                bunch.Archive = bitReader;
            }

            if (bitReader.IsError)
            {
                _logger?.LogWarning("ReceivedPacket: bunch ({bunchDataBits} bits) overflows packet {packetIndex}, aborting packet.", bunchDataBits, session.PacketIndex);
                break;
            }

            inBunch = !bunch.bPartial;
            session.BunchIndex++;

            if (bunch.bHasPackageMapExports)
            {
                ReceiveNetGUIDBunch(bunch.Archive, session);
            }

            if (channel is null)
            {
                channel = new UChannel()
                {
                    ChannelIndex = bunch.ChIndex,
                };
                session.Channels[bunch.ChIndex] = channel;
            }
            bunch.Channel = channel;

            if (_useDirectPacketPipeline)
            {
                if (!bunch.bPartial && !bunch.bHasMustBeMappedGUIDs && !bunch.bClose)
                {
                    if (bunch.bReliable)
                    {
                        session.InReliable = bunch.ChSequence;
                    }

                    ProcessBunchCore(bunch, bitReader, session);
                }
                else
                {
                    ReceivedNextBunchCore(bunch, session);
                }
            }
            else
            {
                ReceivedRawBunch(bunch, session);
            }

            if (inBunch)
            {
                bitReader.RestoreTempEnd(FBitArchiveEndIndex.BUNCH);
                inBunch = false;
            }
                }
            }
            catch (Exception ex)
            {
                if (inBunch)
                {
                    bitReader.RestoreTempEnd(FBitArchiveEndIndex.BUNCH);
                    inBunch = false;
                }

                _logger?.LogError(ex, "failed ReceivedRawBunch, index: {BunchIndex}", session.BunchIndex);
            }
        }

        if (!bitReader.AtEnd())
        {
            _logger?.LogWarning("Packet {PacketIndex} not fully read...", session.PacketIndex);
        }
    }

    /// <summary>
    /// Receive an <see cref="INetFieldExportGroup"/> after receiving properties.
    /// </summary>
    protected abstract void OnExportRead(uint channelIndex, INetFieldExportGroup? exportGroup);

    /// <summary>
    /// Receive an <see cref="INetFieldExportGroup"/> after receiving properties for the specified <paramref name="session"/>.
    /// </summary>
    protected virtual void OnExportRead(ReplayParseSession session, uint channelIndex, INetFieldExportGroup? exportGroup)
        => OnExportRead(channelIndex, exportGroup);

    /// <summary>
    /// Receive an <see cref="IExternalData"/> group.
    /// </summary>
    protected abstract void OnExternalDataRead(uint channelIndex, IExternalData? exportGroup);

    /// <summary>
    /// Receive an <see cref="IExternalData"/> group for the specified <paramref name="session"/>.
    /// </summary>
    protected virtual void OnExternalDataRead(ReplayParseSession session, uint channelIndex, IExternalData? exportGroup)
        => OnExternalDataRead(channelIndex, exportGroup);

    /// <summary>
    /// Receive a <see cref="NetDeltaUpdate"/>.
    /// </summary>
    protected abstract void OnNetDeltaRead(uint channelIndex, NetDeltaUpdate update);

    /// <summary>
    /// Receive a <see cref="NetDeltaUpdate"/> for the specified <paramref name="session"/>.
    /// </summary>
    protected virtual void OnNetDeltaRead(ReplayParseSession session, uint channelIndex, NetDeltaUpdate update)
        => OnNetDeltaRead(channelIndex, update);

    /// <summary>
    /// After receiving propteries for this <paramref name="exportGroup"/> indicate wheter it can be ignored for the rest of the replay (on the given channel)
    /// or if it can be ignored for the rest of the replay.
    /// Useful to minimize the parsing, e.g. if you're only interested in the initial values and not subsequent updates.
    /// </summary>
    protected virtual bool IgnoreGroupOnChannel(uint channelIndex, INetFieldExportGroup exportGroup) => true;

    /// <summary>
    /// Notifies when a new actor channel is created.
    /// </summary>
    protected virtual void OnChannelOpened(uint channelIndex, NetworkGUID? actor)
    {

    }

    /// <summary>
    /// Notifies when a new actor channel is created for the specified <paramref name="session"/>.
    /// </summary>
    protected virtual void OnChannelOpened(ReplayParseSession session, uint channelIndex, NetworkGUID? actor)
        => OnChannelOpened(channelIndex, actor);

    /// <summary>
    /// Notifies when a channel is closed.
    /// </summary>
    protected virtual void OnChannelClosed(uint channelIndex, NetworkGUID? actor)
    {

    }

    /// <summary>
    /// Notifies when a channel is closed for the specified <paramref name="session"/>.
    /// </summary>
    protected virtual void OnChannelClosed(ReplayParseSession session, uint channelIndex, NetworkGUID? actor)
        => OnChannelClosed(channelIndex, actor);

    /// <summary>
    /// Chunks can be encrypted with the <see cref="ReplayInfo.EncryptionKey"/>. If the replay is encrypted this method needs to be implemented.
    /// see https://github.com/EpicGames/UnrealEngine/blob/12dbd9877379223a839e59ceb92131a7e400aae5/Engine/Source/Runtime/NetworkReplayStreaming/LocalFileNetworkReplayStreaming/Public/LocalFileNetworkReplayStreaming.h#L475
    /// </summary>
    protected virtual FArchive DecryptBuffer(FArchive archive, int size) => DecryptBuffer(archive, size, DefaultSession);

    /// <summary>
    /// Chunks can be encrypted with the <see cref="ReplayInfo.EncryptionKey"/>. If the replay is encrypted this method needs to be implemented.
    /// </summary>
    protected virtual FArchive DecryptBuffer(FArchive archive, int size, ReplayParseSession session)
    {
        if (!session.Replay.Info.IsEncrypted)
        {
            return archive;
        }

        _logger?.LogError("Replay is marked as encrypted. Make sure to implement this method to decrypt the chunks.");
        throw new NotImplementedException("Replay is marked as encrypted. Make sure to implement this method to decrypt the chunks.");
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Private/Serialization/CompressedChunkInfo.cpp#L9
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Plugins/Runtime/PacketHandlers/CompressionComponents/Oodle/Source/OodleHandlerComponent/Private/OodleArchives.cpp#L21
    /// </summary>
    protected virtual FArchive Decompress(FArchive archive) => Decompress(archive, DefaultSession);

    /// <summary>
    /// Decompresses a chunk archive using the provided <paramref name="session"/>.
    /// </summary>
    protected virtual FArchive Decompress(FArchive archive, ReplayParseSession session)
    {
        if (!session.Replay.Info.IsCompressed)
        {
            return archive;
        }

        var decompressedSize = archive.ReadInt32();
        var compressedSize = archive.ReadInt32();
        var compressedBuffer = archive.ReadBytes(compressedSize);

        _logger?.LogDebug("Decompressing archive from {compressedSize} to {decompressedSize}.", compressedSize, decompressedSize);
        throw new NotImplementedException("Replay is marked as compressed. Make sure to implement this method to decompress the chunks");
    }
}
