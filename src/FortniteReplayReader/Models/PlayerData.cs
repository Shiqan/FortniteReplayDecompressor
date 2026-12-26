using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed class PlayerData
{
    private readonly List<PlayerMovement> _locations = new(64);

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
    public FRepMovement? ReplicatedMovement { get; init; }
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
