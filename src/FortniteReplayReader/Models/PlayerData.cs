using System.Collections;
using System.Runtime.CompilerServices;
using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class PlayerData
{
    private readonly ChunkedMovementList _locations = new();

    public PlayerData(FortPlayerState playerState)
    {
        ArgumentNullException.ThrowIfNull(playerState);

        Id = playerState.PlayerId is null ? playerState.PlayerID : (int?)playerState.PlayerId;
        EpicId = playerState.UniqueId ?? playerState.UniqueID;
        BotId = playerState.BotUniqueId;
        IsBot = playerState.bIsABot == true;
        PlayerNameCustomOverride = playerState.PlayerNameCustomOverride?.Text;
        IsGameSessionOwner = playerState.bIsGameSessionOwner;
        PlayerNumber = playerState.WorldPlayerId is not null ? (int?)playerState.WorldPlayerId : null;
        StreamerModeName = playerState.StreamerModeName?.Text;
        IsPartyLeader = playerState.PartyOwnerUniqueId == playerState.UniqueId || playerState.PartyOwnerUniqueId == playerState.UniqueID;
        TeamIndex = playerState.TeamIndex;
        Level = playerState.Level;
        SeasonLevelUIDisplay = playerState.SeasonLevelUIDisplay;
        PlatformUniqueNetId = playerState.PlatformUniqueNetId;
        Platform = playerState.Platform;
        HasFinishedLoading = playerState.bHasFinishedLoading;
        HasStartedPlaying = playerState.bHasStartedPlaying;
        IsUsingAnonymousMode = playerState.bUsingAnonymousMode;
        IsUsingStreamerMode = playerState.bUsingStreamerMode;

        Cosmetics = new Cosmetics
        {
            CharacterBodyType = playerState.CharacterBodyType,
            HeroType = playerState.HeroType?.Name,
            CharacterGender = playerState.CharacterGender
        };
    }

    public int? Id { get; init; }
    public string? PlayerId => IsBot ? BotId : EpicId ?? PlatformUniqueNetId;
    public string? EpicId { get; init; }
    public string? PlatformUniqueNetId { get; init; }
    public string? BotId { get; init; }
    public bool IsBot { get; init; }
    public string? PlayerName { get; internal set; }
    public string? PlayerNameCustomOverride { get; init; }
    public string? StreamerModeName { get; init; }
    public string? Platform { get; init; }
    public int? Level { get; init; }
    public uint? SeasonLevelUIDisplay { get; init; }

    public uint? InventoryId { get; internal set; }

    public int? PlayerNumber { get; init; }
    public int? TeamIndex { get; internal set; }
    public bool IsPartyLeader { get; init; }
    public bool IsReplayOwner { get; internal set; }
    public bool? IsGameSessionOwner { get; init; }
    public bool? HasFinishedLoading { get; init; }
    public bool? HasStartedPlaying { get; init; }
    public bool? HasThankedBusDriver { get; internal set; }
    public bool? IsUsingStreamerMode { get; init; }
    public bool? IsUsingAnonymousMode { get; init; }
    public bool? Disconnected { get; internal set; }

    public uint? RebootCounter { get; internal set; }
    public int? Placement { get; internal set; }
    public uint? Kills { get; internal set; }
    public uint? TeamKills { get; internal set; }
    public int? DeathCause { get; internal set; }
    public int? DeathCircumstance { get; internal set; }
    public IEnumerable<string?>? DeathTags { get; internal set; }
    public FVector? DeathLocation { get; internal set; }
    public float? DeathTime { get; internal set; }
    public double? DeathTimeDouble { get; internal set; }
    public Cosmetics Cosmetics { get; }
    public uint? CurrentWeapon { get; internal set; }

    public IReadOnlyList<PlayerMovement> Locations => _locations;

    internal void AddLocation(PlayerMovement movement) => _locations.Add(movement);

    private sealed class ChunkedMovementList : IReadOnlyList<PlayerMovement>
    {
        private const int ChunkShift = 7;
        private const int ChunkSize = 1 << ChunkShift;
        private const int ChunkMask = ChunkSize - 1;

        private PlayerMovement[]?[] _chunks = new PlayerMovement[4][];
        private int _count;

        public int Count => _count;

        public PlayerMovement this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return _chunks[index >> ChunkShift]![index & ChunkMask];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(PlayerMovement item)
        {
            var idx = _count;
            var chunkIdx = idx >> ChunkShift;
            if (chunkIdx >= _chunks.Length)
            {
                Array.Resize(ref _chunks, _chunks.Length * 2);
            }

            var chunk = _chunks[chunkIdx];
            if (chunk is null)
            {
                chunk = new PlayerMovement[ChunkSize];
                _chunks[chunkIdx] = chunk;
            }

            chunk[idx & ChunkMask] = item;
            _count = idx + 1;
        }

        public IEnumerator<PlayerMovement> GetEnumerator()
        {
            for (var i = 0; i < _count; i++)
            {
                yield return _chunks[i >> ChunkShift]![i & ChunkMask];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

public sealed class Cosmetics
{
    public int? CharacterGender { get; init; }
    public int? CharacterBodyType { get; init; }
    public string? Parts { get; internal set; }
    public IEnumerable<string?>? VariantRequiredCharacterParts { get; internal set; }
    public string? HeroType { get; init; }
    public string? BannerIconId { get; internal set; }
    public string? BannerColorId { get; internal set; }
    public IEnumerable<string?>? ItemWraps { get; internal set; }
    public string? SkyDiveContrail { get; internal set; }
    public string? Glider { get; internal set; }
    public string? Pickaxe { get; internal set; }
    public bool? IsDefaultCharacter { get; internal set; }
    public string? Character { get; internal set; }
    public string? Backpack { get; internal set; }
    public string? LoadingScreen { get; internal set; }
    public IEnumerable<string?>? Dances { get; internal set; }
    public string? MusicPack { get; internal set; }
    public string? PetSkin { get; internal set; }
}

public sealed record PlayerMovement
{
    private ulong _boolFlags;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool? GetFlag(int index)
    {
        var b = (int)((_boolFlags >> (index * 2)) & 3UL);
        return b == 0 ? null : b == 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetFlag(int index, bool? value)
    {
        var shift = index * 2;
        var encoded = value.HasValue ? (value.Value ? 2UL : 1UL) : 0UL;
        _boolFlags = (_boolFlags & ~(3UL << shift)) | (encoded << shift);
    }

    public FRepMovement? ReplicatedMovement { get; init; }
    public float? ReplicatedWorldTimeSeconds { get; init; }
    public double? ReplicatedWorldTimeSecondsDouble { get; init; }
    public float? LastUpdateTime { get; init; }

    public bool? bIsCrouched { get => GetFlag(0); init => SetFlag(0, value); }
    public bool? bIsSprinting { get => GetFlag(1); init => SetFlag(1, value); }
    public bool? bIsJumping { get => GetFlag(2); init => SetFlag(2, value); }
    public bool? bIsSlopeSliding { get => GetFlag(3); init => SetFlag(3, value); }

    public bool? bIsZiplining { get => GetFlag(4); init => SetFlag(4, value); }
    public bool? bIsTargeting { get => GetFlag(5); init => SetFlag(5, value); }

    public bool? bIsDBNO { get => GetFlag(6); init => SetFlag(6, value); }

    public bool? bIsHonking { get => GetFlag(7); init => SetFlag(7, value); }
    public bool? bIsInAnyStorm { get => GetFlag(8); init => SetFlag(8, value); }

    public bool? bIsWaitingForEmoteInteraction { get => GetFlag(9); init => SetFlag(9, value); }
    public bool? bIsPlayingEmote { get => GetFlag(10); init => SetFlag(10, value); }

    public bool? bIsSkydiving { get => GetFlag(11); init => SetFlag(11, value); }
    public bool? bIsSkydivingFromLaunchPad { get => GetFlag(12); init => SetFlag(12, value); }
    public bool? bIsSkydivingFromBus { get => GetFlag(13); init => SetFlag(13, value); }
    public bool? bIsParachuteOpen { get => GetFlag(14); init => SetFlag(14, value); }
    public bool? bIsParachuteForcedOpen { get => GetFlag(15); init => SetFlag(15, value); }
    public bool? bIsInWaterVolume { get => GetFlag(16); init => SetFlag(16, value); }
}
