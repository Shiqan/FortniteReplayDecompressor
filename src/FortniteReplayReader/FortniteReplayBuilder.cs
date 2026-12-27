using System.Diagnostics.CodeAnalysis;
using FortniteReplayReader.Contracts;
using FortniteReplayReader.Models;
using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Weapons;
using Unreal.Core.Models;

namespace FortniteReplayReader;

/// <summary>
/// Responsible for constructing the <see cref="FortniteReplay"/> out of the received exports.
/// </summary>
internal sealed class FortniteReplayBuilder : IFortniteReplayBuilder
{
    private GameData _gameData = new();
    private MapData _mapData = new();
    private readonly List<KillFeedEntry> _killFeed = [];

    private readonly Dictionary<uint, uint> _actorToChannel = new();
    private readonly Dictionary<uint, uint> _channelToActor = new();
    private readonly Dictionary<uint, uint> _pawnChannelToStateChannel = new();
    private readonly Dictionary<uint, PlayerData> _pawnToPlayer = new();

    /// <summary>
    /// Sometimes we receive a PlayerPawn but we havent received the PlayerState yet, so we dont want to processes these yet.
    /// </summary>
    private readonly Dictionary<uint, List<QueuedPlayerPawn>> _queuedPlayerPawns = new();

    private readonly HashSet<uint> _onlySpectatingPlayers = new();
    private readonly Dictionary<uint, PlayerData> _players = new();
    private readonly Dictionary<int, TeamData> _teams = new();
    private readonly Dictionary<uint, Llama> _llamas = new();
    private readonly Dictionary<int, RebootVan> _rebootVans = new();
    private readonly Dictionary<uint, Models.SupplyDrop> _drops = new();

    private readonly Dictionary<uint, Inventory> _inventories = new();
    private readonly Dictionary<uint, WeaponData> _weapons = new();

    private float? _replicatedWorldTimeSeconds = 0;
    private double? _replicatedWorldTimeSecondsDouble = 0;

    public void Reset()
    {
        _gameData = new GameData();
        _mapData = new MapData();
        _killFeed.Clear();

        _actorToChannel.Clear();
        _channelToActor.Clear();
        _pawnChannelToStateChannel.Clear();
        _pawnToPlayer.Clear();
        _queuedPlayerPawns.Clear();
        _onlySpectatingPlayers.Clear();
        _players.Clear();
        _teams.Clear();
        _llamas.Clear();
        _rebootVans.Clear();
        _drops.Clear();
        _inventories.Clear();
        _weapons.Clear();

        _replicatedWorldTimeSeconds = 0;
        _replicatedWorldTimeSecondsDouble = 0;
    }

    public void AddActorChannel(uint channelIndex, uint guid)
    {
        _actorToChannel[guid] = channelIndex;
        _channelToActor[channelIndex] = guid;
    }

    public void RemoveChannel(uint channelIndex)
    {
        _weapons.Remove(channelIndex);
    }

    /// <summary>
    /// Once a replay is fully parsed, add the data build over time to the replay.
    /// </summary>
    public FortniteReplay Build(FortniteReplay replay)
    {
        ArgumentNullException.ThrowIfNull(replay);

        UpdateTeamData();
        replay.GameData = _gameData;
        replay.MapData = _mapData;
        replay.KillFeed = _killFeed.ToArray();
        replay.TeamData = _teams.Values.ToArray();
        replay.PlayerData = _players.Values.ToArray();
        return replay;
    }

    private bool TryGetPlayerDataFromActor(uint guid, [NotNullWhen(true)] out PlayerData? playerData)
    {
        if (_actorToChannel.TryGetValue(guid, out var pawnChannel)
            && _pawnChannelToStateChannel.TryGetValue(pawnChannel, out var stateChannel))
        {
            return _players.TryGetValue(stateChannel, out playerData);
        }

        playerData = null;
        return false;
    }

    private bool TryGetPlayerDataFromPawn(uint pawn, [NotNullWhen(true)] out PlayerData? playerData)
        => _pawnToPlayer.TryGetValue(pawn, out playerData);

    private void HandleQueuedPlayerPawns(uint stateChannelIndex)
    {
        if (_channelToActor.TryGetValue(stateChannelIndex, out var actorId)
            && _queuedPlayerPawns.Remove(actorId, out var playerPawns))
        {
            foreach (var playerPawn in playerPawns)
            {
                UpdatePlayerPawn(playerPawn.ChannelId, playerPawn.PlayerPawn);
            }
        }
    }

    public void UpdateGameState(GameState state)
    {
        if (state is null)
        {
            return;
        }

        _gameData.GameSessionId ??= state.GameSessionId;
        _gameData.UtcTimeStartedMatch ??= state.UtcTimeStartedMatch?.Time;
        _gameData.MatchEndTime ??= state.EndGameStartTime;
        _gameData.MapInfo ??= state.MapInfo?.Name;

        _gameData.IsLargeTeamGame ??= state.bIsLargeTeamGame;
        _gameData.TournamentRound ??= state.EventTournamentRound;

        _gameData.AdditionalPlaylistLevels ??= state.AdditionalPlaylistLevelsStreamed?.Select(i => i.Name);

        _gameData.MaxPlayers ??= state.TeamCount;
        _gameData.TeamSize ??= state.TeamSize;
        _gameData.TeamSize ??= state.ActiveTeamNums?.Length;
        _gameData.TotalBots = state.PlayerBotsLeft > _gameData.TotalBots ? state.PlayerBotsLeft : _gameData.TotalBots;

        _gameData.TotalPlayerStructures ??= state.TotalPlayerStructures;

        _gameData.AircraftStartTime ??= state.AircraftStartTime;
        _gameData.SafeZonesStartTime ??= state.SafeZonesStartTime;

        _mapData.BattleBusFlightPaths ??= state.TeamFlightPaths?.Select(i => new BattleBus(i) { Skin = state.DefaultBattleBus?.Name });

        if (state.ReplicatedWorldTimeSeconds != null)
        {
            _replicatedWorldTimeSeconds = state.ReplicatedWorldTimeSeconds;
        }

        if (state.ReplicatedWorldTimeSecondsDouble != null)
        {
            _replicatedWorldTimeSecondsDouble = state.ReplicatedWorldTimeSecondsDouble;
        }

        _gameData.WinningPlayerIds ??= state.WinningPlayerList;
        _gameData.WinningTeam ??= state.WinningTeam;
        if (_gameData.RecorderId is null && state.RecorderPlayerState?.Value is { } recorderId)
        {
            _gameData.RecorderId = recorderId;

            // The recorder's player state can be read before the game state names it.
            foreach (KeyValuePair<uint, PlayerData> player in _players)
            {
                if (_channelToActor.TryGetValue(player.Key, out uint actorId) && actorId == recorderId)
                {
                    player.Value.IsReplayOwner = true;
                }
            }
        }
    }

    public void UpdatePrivateName(uint channelIndex, PlayerNameData playerNameData)
    {
        if (_players.TryGetValue(channelIndex, out var playerData))
        {
            playerData.PlayerName = playerNameData.DecodedName;
        }
    }

    public void UpdatePlaylistInfo(PlaylistInfo playlist) => _gameData.CurrentPlaylist ??= playlist.Name;

    public void UpdateGameplayModifiers(ActiveGameplayModifier modifier) => _gameData.AddGameplayModifier(modifier.ModifierDef?.Name);

    public void UpdateTeamData()
    {
        _teams.Clear();

        foreach (var playerData in _players.Values)
        {
            if (playerData.TeamIndex is not { } teamIndex)
            {
                continue;
            }

            if (!_teams.TryGetValue(teamIndex, out var teamData))
            {
                teamData = new TeamData
                {
                    TeamIndex = teamIndex,
                    Placement = playerData.Placement,
                    PartyOwnerId = playerData.IsPartyLeader ? playerData.Id : null,
                    TeamKills = playerData.TeamKills
                };
                teamData.AddPlayer(playerData.Id, playerData.PlayerName ?? playerData.PlayerId);
                _teams[teamIndex] = teamData;
                continue;
            }

            teamData.Placement ??= playerData.Placement;
            teamData.TeamKills ??= playerData.TeamKills;
            teamData.AddPlayer(playerData.Id, playerData.PlayerName ?? playerData.PlayerId);

            if (playerData.IsPartyLeader)
            {
                teamData.PartyOwnerId = playerData.Id;
            }
        }
    }

    public void UpdatePlayerState(uint channelIndex, FortPlayerState state)
    {
        if (state.bOnlySpectator == true)
        {
            _onlySpectatingPlayers.Add(channelIndex);
            return;
        }

        if (_onlySpectatingPlayers.Contains(channelIndex))
        {
            return;
        }

        var isNewPlayer = !_players.TryGetValue(channelIndex, out var playerData);

        if (isNewPlayer || playerData is null)
        {
            playerData = new PlayerData(state);

            if (_channelToActor.TryGetValue(channelIndex, out var actorId) && actorId == _gameData.RecorderId)
            {
                playerData.IsReplayOwner = true;
            }

            _players[channelIndex] = playerData;
            isNewPlayer = true;
        }

        if (state.RebootCounter > 0 && state.RebootCounter > playerData.RebootCounter)
        {
            playerData.RebootCounter = state.RebootCounter;
        }

        if (state.RebootCounter > 0 || state.bDBNO != null || state.DeathCause != null || state.DeathLocation != null)
        {
            UpdateKillFeed(playerData, state);
        }

        if (state.TeamIndex > 0)
        {
            playerData.TeamIndex = state.TeamIndex;
        }

        playerData.Placement ??= state.Place;
        playerData.TeamKills = state.TeamKillScore ?? playerData.TeamKills;
        playerData.Kills = state.KillScore ?? playerData.Kills;
        playerData.HasThankedBusDriver ??= state.bThankedBusDriver;
        playerData.Disconnected ??= state.bIsDisconnected;

        playerData.DeathCause ??= state.DeathCause;
        playerData.DeathLocation ??= state.DeathLocation;
        playerData.DeathCircumstance ??= state.DeathCircumstance;
        playerData.DeathTags ??= state.DeathTags?.Tags?.Select(i => i.TagName);

        if (state.DeathTags != null)
        {
            playerData.DeathTime = _replicatedWorldTimeSeconds;
            playerData.DeathTimeDouble = _replicatedWorldTimeSecondsDouble;
        }

        playerData.Cosmetics.Parts ??= state.Parts?.Name;
        playerData.Cosmetics.VariantRequiredCharacterParts ??= state.VariantRequiredCharacterParts?.Select(i => i.Name);

        if (isNewPlayer)
        {
            HandleQueuedPlayerPawns(channelIndex);
        }
    }

    public void UpdateKillFeed(PlayerData data, FortPlayerState state)
    {
        var entry = new KillFeedEntry
        {
            ReplicatedWorldTimeSeconds = _replicatedWorldTimeSeconds,
            ReplicatedWorldTimeSecondsDouble = _replicatedWorldTimeSecondsDouble,
            PlayerId = data.Id,
            PlayerName = data.PlayerId,
            PlayerIsBot = data.IsBot,
            IsRevived = state.RebootCounter != null,
            IsDowned = state.bDBNO == true,
            Distance = state.Distance,
            DeathCause = state.DeathCause,
            DeathLocation = state.DeathLocation,
            DeathCircumstance = state.DeathCircumstance,
            DeathTags = state.DeathTags?.Tags?.Select(i => i.TagName)
        };

        if (_actorToChannel.TryGetValue(state.FinisherOrDowner.GetValueOrDefault(), out var actorChannelIndex)
            && _players.TryGetValue(actorChannelIndex, out var finisherOrDownerData))
        {
            entry.FinisherOrDowner = finisherOrDownerData.Id;
            entry.FinisherOrDownerName = finisherOrDownerData.PlayerId;
            entry.FinisherOrDownerIsBot = finisherOrDownerData.IsBot;
        }

        _killFeed.Add(entry);
    }

    public void UpdatePlayerPawn(uint channelIndex, PlayerPawn pawn)
    {
        PlayerData? playerState;

        if (pawn.PlayerState.HasValue)
        {
            // Update _pawnChannelToStateChannel everytime we receive a PlayerState value for a given channel
            var actorId = pawn.PlayerState.Value;
            if (_actorToChannel.TryGetValue(actorId, out var stateChannelIndex)
                && _players.TryGetValue(stateChannelIndex, out playerState))
            {
                _pawnChannelToStateChannel[channelIndex] = stateChannelIndex;
                _pawnToPlayer[channelIndex] = playerState;
            }
            else if (_actorToChannel.TryGetValue(actorId, out stateChannelIndex)
                && _onlySpectatingPlayers.Contains(stateChannelIndex))
            {
                return;
            }
            else
            {
                if (!_queuedPlayerPawns.TryGetValue(actorId, out var playerPawns))
                {
                    playerPawns = [];
                    _queuedPlayerPawns[actorId] = playerPawns;
                }

                playerPawns.Add(new QueuedPlayerPawn(channelIndex, pawn));
                return;
            }
        }
        else if (!TryGetPlayerDataFromPawn(channelIndex, out playerState))
        {
            return;
        }

        if (pawn.Character is not null) playerState.Cosmetics.Character ??= pawn.Character.Name;
        if (pawn.BannerColorId is not null) playerState.Cosmetics.BannerColorId ??= pawn.BannerColorId;
        if (pawn.BannerIconId is not null) playerState.Cosmetics.BannerIconId ??= pawn.BannerIconId;
        if (pawn.bIsDefaultCharacter is not null) playerState.Cosmetics.IsDefaultCharacter ??= pawn.bIsDefaultCharacter;
        if (pawn.Backpack is not null) playerState.Cosmetics.Backpack ??= pawn.Backpack.Name;
        if (pawn.PetSkin is not null) playerState.Cosmetics.PetSkin ??= pawn.PetSkin.Name;
        if (pawn.Glider is not null) playerState.Cosmetics.Glider ??= pawn.Glider.Name;
        if (pawn.LoadingScreen is not null) playerState.Cosmetics.LoadingScreen ??= pawn.LoadingScreen.Name;
        if (pawn.MusicPack is not null) playerState.Cosmetics.MusicPack ??= pawn.MusicPack.Name;
        if (pawn.Pickaxe is not null) playerState.Cosmetics.Pickaxe ??= pawn.Pickaxe.Name;
        if (pawn.SkyDiveContrail is not null) playerState.Cosmetics.SkyDiveContrail ??= pawn.SkyDiveContrail.Name;
        if (pawn.Dances is not null) playerState.Cosmetics.Dances ??= pawn.Dances.Select(i => i.Name);
        if (pawn.ItemWraps is not null) playerState.Cosmetics.ItemWraps ??= pawn.ItemWraps.Select(i => i.Name);

        if (pawn.CurrentWeapon != null)
        {
            playerState.CurrentWeapon = pawn.CurrentWeapon;
        }

        if (pawn.ReplicatedMovement != null)
        {
            playerState.AddLocation(new PlayerMovement
            {
                ReplicatedMovement = pawn.ReplicatedMovement,
                ReplicatedWorldTimeSeconds = _replicatedWorldTimeSeconds,
                ReplicatedWorldTimeSecondsDouble = _replicatedWorldTimeSecondsDouble,
                LastUpdateTime = pawn.ReplayLastTransformUpdateTimeStamp,
                bIsCrouched = pawn.bIsCrouched,
                bIsInAnyStorm = pawn.bIsInAnyStorm,
                bIsZiplining = pawn.bIsZiplining,
                bIsTargeting = pawn.bIsTargeting,
                bIsHonking = pawn.bIsHonking,
                bIsJumping = pawn.bIsJumping,
                bIsPlayingEmote = pawn.bIsPlayingEmote,
                bIsSprinting = pawn.bIsSprinting,
                bIsWaitingForEmoteInteraction = pawn.bIsWaitingForEmoteInteraction,
                bIsSlopeSliding = pawn.bIsSlopeSliding,
                bIsSkydiving = pawn.bIsSkydiving,
                bIsSkydivingFromLaunchPad = pawn.bIsSkydivingFromLaunchPad,
                bIsSkydivingFromBus = pawn.bIsSkydivingFromBus,
                bIsParachuteOpen = pawn.bIsParachuteOpen,
                bIsParachuteForcedOpen = pawn.bIsParachuteForcedOpen,
                bIsDBNO = pawn.bIsDBNO,
                bIsInWaterVolume = pawn.bIsInWaterVolume,
            });
        }
    }

    public void UpdateInventory(uint channelIndex, FortInventory fortInventory)
    {
        if (!_inventories.TryGetValue(channelIndex, out var inventory))
        {
            // TODO updates for unknown parent inventory !?
            // TODO receive inventory for some random channel without replaypawn...?
            if (!fortInventory.ReplayPawn.HasValue)
            {
                return;
            }

            inventory = new Inventory
            {
                Id = channelIndex,
                ReplayPawn = fortInventory.ReplayPawn
            };
            _inventories[channelIndex] = inventory;
        }

        if (fortInventory.ReplayPawn > 0)
        {
            inventory.ReplayPawn = fortInventory.ReplayPawn;
        }

        if (!inventory.PlayerId.HasValue
            && TryGetPlayerDataFromActor(inventory.ReplayPawn.GetValueOrDefault(), out var playerData))
        {
            inventory.PlayerId = playerData.Id;
            inventory.PlayerName = playerData.PlayerId;
            playerData.InventoryId = inventory.Id;
        }

        if (!fortInventory.A.HasValue)
        {
            return;
        }

        inventory.AddItem(new InventoryItem
        {
            Count = fortInventory.Count,
            ItemDefinition = fortInventory.ItemDefinition?.Name,
            OrderIndex = fortInventory.OrderIndex,
            Durability = fortInventory.Durability,
            Level = fortInventory.Level,
            LoadedAmmo = fortInventory.LoadedAmmo,
            A = fortInventory.A,
            B = fortInventory.B,
            C = fortInventory.C,
            D = fortInventory.D
        });
    }

    public void UpdateWeapon(uint channelIndex, BaseWeapon weapon)
    {
        if (!_weapons.TryGetValue(channelIndex, out var newWeapon))
        {
            newWeapon = new WeaponData();
            _weapons[channelIndex] = newWeapon;
        }

        newWeapon.bIsEquippingWeapon ??= weapon.bIsEquippingWeapon;
        newWeapon.bIsReloadingWeapon ??= weapon.bIsReloadingWeapon;
        newWeapon.WeaponLevel ??= weapon.WeaponLevel;
        newWeapon.AmmoCount ??= weapon.AmmoCount;
        newWeapon.LastFireTimeVerified ??= weapon.LastFireTimeVerified;
        newWeapon.A ??= weapon.A;
        newWeapon.B ??= weapon.B;
        newWeapon.C ??= weapon.C;
        newWeapon.D ??= weapon.D;
        newWeapon.WeaponName ??= weapon.WeaponData?.Name;
    }

    public void UpdateSafeZones(SafeZoneIndicator safeZone)
    {
        if (safeZone.SafeZoneStartShrinkTime <= 0 && safeZone.SafeZoneFinishShrinkTime <= 0)
        {
            return;
        }

        _mapData.AddSafeZone(new SafeZone(safeZone));
    }

    public void UpdateLlama(uint channelIndex, SupplyDropLlama supplyDropLlama)
    {
        if (!_llamas.TryGetValue(channelIndex, out var llama))
        {
            llama = new Llama(channelIndex, supplyDropLlama);
            _mapData.AddLlama(llama);
            _llamas.Add(channelIndex, llama);
            return;
        }

        llama.LandingLocation ??= supplyDropLlama.FinalDestination;

        if (supplyDropLlama.Looted)
        {
            llama.Looted = true;
            llama.LootedTime = _replicatedWorldTimeSeconds;
            llama.LootedTimeDouble = _replicatedWorldTimeSecondsDouble;
        }

        if (supplyDropLlama.bHasSpawnedPickups)
        {
            llama.HasSpawnedPickups = true;
        }
    }

    public void UpdateSupplyDrop(uint channelIndex, Models.NetFieldExports.SupplyDrop supplyDrop)
    {
        if (!_drops.TryGetValue(channelIndex, out var drop))
        {
            drop = new Models.SupplyDrop(channelIndex, supplyDrop);
            _mapData.AddSupplyDrop(drop);
            _drops.Add(channelIndex, drop);
            return;
        }

        if (supplyDrop.Opened)
        {
            drop.Looted = true;
            drop.LootedTime = _replicatedWorldTimeSeconds;
            drop.LootedTimeDouble = _replicatedWorldTimeSecondsDouble;
        }

        if (supplyDrop.BalloonPopped)
        {
            drop.BalloonPopped = true;
            drop.BalloonPoppedTime = _replicatedWorldTimeSeconds;
            drop.BalloonPoppedTimeDouble = _replicatedWorldTimeSecondsDouble;
        }

        if (supplyDrop.bHasSpawnedPickups)
        {
            drop.HasSpawnedPickups = true;
        }

        if (supplyDrop.LandingLocation != null)
        {
            drop.LandingLocation = supplyDrop.LandingLocation;
        }
    }

    public void UpdateRebootVan(uint channelIndex, SpawnMachineRepData spawnMachine)
    {
        if (!_rebootVans.ContainsKey(spawnMachine.SpawnMachineRepDataHandle))
        {
            var rebootVan = new RebootVan(spawnMachine);
            _mapData.AddRebootVan(rebootVan);
            _rebootVans.Add(spawnMachine.SpawnMachineRepDataHandle, rebootVan);
        }
    }

    public void UpdatePoiManager(FortPoiManager poiManager)
    {
        _mapData.GridCountX ??= poiManager.GridCountX;
        _mapData.GridCountY ??= poiManager.GridCountY;
        _mapData.WorldGridStart ??= poiManager.WorldGridStart;
        _mapData.WorldGridEnd ??= poiManager.WorldGridEnd;
        _mapData.WorldGridSpacing ??= poiManager.WorldGridSpacing;
        _mapData.WorldGridTotalSize ??= poiManager.WorldGridTotalSize;
    }
}
