using FortniteReplayReader.Models;
using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Weapons;
using Unreal.Core.Models;

namespace FortniteReplayReader.Contracts;

/// <summary>
/// Aggregates parsed network exports into a structured <see cref="FortniteReplay"/> instance.
/// </summary>
public interface IFortniteReplayBuilder
{
    /// <summary>
    /// Resets accumulated builder state before parsing a new replay.
    /// </summary>
    void Reset();

    /// <summary>
    /// Associates an open actor channel index with its network GUID.
    /// </summary>
    void AddActorChannel(uint channelIndex, uint guid);

    /// <summary>
    /// Removes an actor channel mapping when closed.
    /// </summary>
    void RemoveChannel(uint channelIndex);

    /// <summary>
    /// Updates match-level state from a <see cref="GameState"/> export.
    /// </summary>
    void UpdateGameState(GameState state);

    /// <summary>
    /// Updates the player's decoded private display name.
    /// </summary>
    void UpdatePrivateName(uint channelIndex, PlayerNameData playerNameData);

    /// <summary>
    /// Updates active playlist metadata.
    /// </summary>
    void UpdatePlaylistInfo(PlaylistInfo playlist);

    /// <summary>
    /// Updates active gameplay modifiers for the match.
    /// </summary>
    void UpdateGameplayModifiers(ActiveGameplayModifier modifier);

    /// <summary>
    /// Updates player state for the specified channel.
    /// </summary>
    void UpdatePlayerState(uint channelIndex, FortPlayerState state);

    /// <summary>
    /// Updates player pawn transform and cosmetics for the specified channel.
    /// </summary>
    void UpdatePlayerPawn(uint channelIndex, PlayerPawn pawn);

    /// <summary>
    /// Updates inventory state for the specified channel.
    /// </summary>
    void UpdateInventory(uint channelIndex, FortInventory fortInventory);

    /// <summary>
    /// Updates weapon state for the specified channel.
    /// </summary>
    void UpdateWeapon(uint channelIndex, BaseWeapon weapon);

    /// <summary>
    /// Appends safe zone indicator updates.
    /// </summary>
    void UpdateSafeZones(SafeZoneIndicator safeZone);

    /// <summary>
    /// Updates llama entity state for the specified channel.
    /// </summary>
    void UpdateLlama(uint channelIndex, SupplyDropLlama supplyDropLlama);

    /// <summary>
    /// Updates supply drop entity state for the specified channel.
    /// </summary>
    void UpdateSupplyDrop(uint channelIndex, Models.NetFieldExports.SupplyDrop supplyDrop);

    /// <summary>
    /// Updates reboot van state for the specified channel.
    /// </summary>
    void UpdateRebootVan(uint channelIndex, SpawnMachineRepData spawnMachine);

    /// <summary>
    /// Updates point-of-interest map grid metadata.
    /// </summary>
    void UpdatePoiManager(FortPoiManager poiManager);

    /// <summary>
    /// Finalizes and attaches the built data onto <paramref name="replay"/>.
    /// </summary>
    /// <param name="replay">The replay instance populated by core parsing.</param>
    /// <returns>The populated <see cref="FortniteReplay"/>.</returns>
    FortniteReplay Build(FortniteReplay replay);
}
