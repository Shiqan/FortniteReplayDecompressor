using System.Reflection;
using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Builds;
using FortniteReplayReader.Models.NetFieldExports.RPC;
using FortniteReplayReader.Models.NetFieldExports.Vehicles;
using FortniteReplayReader.Models.NetFieldExports.Weapons;
using Unreal.Core;
using Unreal.Core.Attributes;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;
using Xunit;

namespace FortniteReplayReader.Test;

public class NetFieldMetadataGeneratorTest
{
    [Fact]
    public void AllPublicFortniteReplayReaderRegistrableTypes_HaveGeneratedMetadataAndFactories()
    {
        var publicRegistrableTypes = typeof(FortniteReplayBuilder).Assembly
            .GetExportedTypes()
            .Where(t =>
                !t.IsInterface &&
                !t.IsAbstract &&
                (typeof(INetFieldExportGroup).IsAssignableFrom(t) ||
                 typeof(IProperty).IsAssignableFrom(t) ||
                 t.IsDefined(typeof(NetFieldExportGroupAttribute), inherit: false) ||
                 t.IsDefined(typeof(NetFieldExportGroupPrefixAttribute), inherit: false) ||
                 t.IsDefined(typeof(NetFieldExportSubGroupAttribute), inherit: false) ||
                 t.IsDefined(typeof(NetFieldExportClassNetCacheAttribute), inherit: false) ||
                 t.IsDefined(typeof(PlayerControllerAttribute), inherit: false)))
            .ToArray();

        Assert.NotEmpty(publicRegistrableTypes);

        foreach (var type in publicRegistrableTypes)
        {
            Assert.True(
                GeneratedNetFieldMetadataRegistry.TryGet(type, out var metadata),
                $"Expected source-generated metadata for public type '{type.FullName}'.");

            if (typeof(INetFieldExportGroup).IsAssignableFrom(type))
            {
                Assert.NotNull(metadata.ExportFactory);
                Assert.IsType(type, metadata.ExportFactory());

                foreach (var prop in metadata.Properties)
                {
                    Assert.NotNull(prop.Setter);
                }
            }

            if (typeof(IProperty).IsAssignableFrom(type))
            {
                Assert.NotNull(metadata.PropertyFactory);
                Assert.IsType(type, metadata.PropertyFactory());
            }
        }
    }

    [Fact]
    public void InheritedPropertiesAndSpecialAttributes_AreGeneratedCorrectly()
    {
        // Multi-level inheritance: WoodWall : BaseBuild
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(WoodWall), out var woodWallMeta));
        var healthProp = Assert.Single(woodWallMeta.Properties, p => p.ExportName == "Health");
        Assert.NotNull(healthProp.Setter);
        var wall = new WoodWall();
        healthProp.Setter(wall, (short)150);
        Assert.Equal((short)150, wall.Health);
        healthProp.Setter(wall, healthProp.DefaultValue);
        Assert.Null(wall.Health);

        // Minigun : BaseWeapon
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(Minigun), out var minigunMeta));
        Assert.Contains(minigunMeta.Properties, p => p.ExportName == "AmmoCount" && p.Setter is not null);

        // GameplayCueAdded : GameplayCue
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(GameplayCueAdded), out var cueMeta));
        Assert.Contains(cueMeta.Properties, p => p.ExportName == "GameplayCueTag" && p.Setter is not null);

        // BoatMissleClassNetCache : BaseExplosion (inherited RPC properties)
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(BoatMissleClassNetCache), out var boatRpcMeta));
        Assert.NotEmpty(boatRpcMeta.ClassNetCacheProperties);

        // SniperRifleBullet : BaseProjectile (multi-level inheritance)
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(SniperRifleBullet), out var bulletMeta));
        Assert.Contains(bulletMeta.Properties, p => p.ExportName == "FireStartLoc" && p.Setter is not null);
        Assert.Contains(bulletMeta.Properties, p => p.ExportName == "ReplicatedMovement" && p.HasRepMovement);

        // Handles: HealthSet
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(HealthSet), out var healthSetMeta));
        var healthCurrent = Assert.Single(healthSetMeta.Properties, p => p.IsHandle && p.Handle == 1u);
        Assert.NotNull(healthCurrent.Setter);
        var healthSet = new HealthSet();
        healthCurrent.Setter(healthSet, 95.5f);
        Assert.Equal(95.5f, healthSet.HealthCurrentValue);

        // Prefix: PlayerBuild
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(PlayerBuild), out var playerBuildMeta));
        Assert.Equal("/Game/Building/ActorBlueprints/Player/", playerBuildMeta.GroupPrefix);
        Assert.Equal(ParseMode.Full, playerBuildMeta.GroupPrefixMinimalParseMode);

        // Dual attribute: ReplayPC
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(ReplayPC), out var replayPcMeta));
        Assert.Equal("/Game/Spectating/BP_ReplayPC_Athena.BP_ReplayPC_Athena_C", replayPcMeta.GroupPath);
        Assert.Equal("BP_ReplayPC_Athena_C", replayPcMeta.PlayerControllerPath);

        // RepMovement quantization values preserved (RoundTwoDecimals == 2, ByteComponents == 0, RoundWholeNumber == 0)
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(SupplyDrop), out var supplyDropMeta));
        var supplyMove = Assert.Single(supplyDropMeta.Properties, p => p.ExportName == "ReplicatedMovement");
        Assert.True(supplyMove.HasRepMovement);
        Assert.Equal(VectorQuantization.RoundWholeNumber, supplyMove.LocationQuantizationLevel);
        Assert.Equal(RotatorQuantization.ByteComponents, supplyMove.RotationQuantizationLevel);
        Assert.Equal(VectorQuantization.RoundWholeNumber, supplyMove.VelocityQuantizationLevel);

        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(Boat), out var boatMeta));
        var boatMove = Assert.Single(boatMeta.Properties, p => p.ExportName == "ReplicatedMovement");
        Assert.Equal(VectorQuantization.RoundWholeNumber, boatMove.LocationQuantizationLevel);
        Assert.Equal(RotatorQuantization.ShortComponents, boatMove.RotationQuantizationLevel);
        Assert.Equal(VectorQuantization.RoundTwoDecimals, boatMove.VelocityQuantizationLevel);

        // Dual interface: PlaylistInfo (INetFieldExportGroup + IProperty)
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(PlaylistInfo), out var playlistMeta));
        Assert.NotNull(playlistMeta.ExportFactory);
        Assert.NotNull(playlistMeta.PropertyFactory);

        // SubGroup: FortItemEntryStateValue
        Assert.True(GeneratedNetFieldMetadataRegistry.TryGet(typeof(FortItemEntryStateValue), out var subGroupMeta));
        Assert.Equal("/Script/FortniteGame.FortPickupAthena", subGroupMeta.SubGroupPath);
    }

    [Fact]
    public void GeneratedMetadata_ZeroRuntimeFallbackOnFullRegistry()
    {
        var registry = NetFieldTypeRegistry.FromAssemblies(
            [typeof(Unreal.Core.NetFieldParser).Assembly, typeof(FortniteReplayBuilder).Assembly],
            ParseMode.Ignore);

        Assert.True(registry.WillReadType("/Script/FortniteGame.FortPlayerStateAthena"));
        Assert.True(registry.WillReadType("/Game/Building/ActorBlueprints/Player/Wood/L1/PBWA_W1_Solid.PBWA_W1_Solid_C"));
        Assert.True(registry.WillReadType("/Game/Building/ActorBlueprints/Player/Custom_C"));
        Assert.True(registry.WillReadClassNetCache("B_Prj_Meatball_Missile_C_ClassNetCache"));
        Assert.Contains("BP_ReplayPC_Athena_C", registry.PlayerControllerGroups);
    }
}
