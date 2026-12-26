using Unreal.Core.Contracts;
using Unreal.Core.Models.Enums;
using Xunit;

namespace Unreal.Core.Test;

public class GeneratedNetFieldMetadataTest
{
    [Fact]
    public void AllPublicUnrealCoreRegistrableTypes_UseGeneratedMetadataWithoutRuntimeEmit()
    {
        var publicRegistrableTypes = typeof(NetFieldTypeRegistry).Assembly
            .GetExportedTypes()
            .Where(NetFieldRegistryOptions.IsRegistrableType)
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
            }

            if (typeof(IProperty).IsAssignableFrom(type))
            {
                Assert.NotNull(metadata.PropertyFactory);
                Assert.IsType(type, metadata.PropertyFactory());
            }
        }

        var registry = new NetFieldTypeRegistry(publicRegistrableTypes, ParseMode.Ignore);
        Assert.Equal(0, registry.RuntimeFallbackTypeCount);
        Assert.Equal(0, registry.RuntimeDynamicSetterCount);
        Assert.Equal(0, registry.LinqCache.RuntimeCompiledFactoryCount);

        foreach (var propertyType in registry.PropertyTypes)
        {
            var created = registry.LinqCache.CreatePropertyObject(propertyType);
            Assert.IsType(propertyType, created);
        }

        Assert.Equal(0, registry.LinqCache.RuntimeCompiledFactoryCount);
    }

    [Fact]
    public void PublicTestExportTypes_UseGeneratedMetadataAndZeroRuntimeSetters()
    {
        var registry = new NetFieldTypeRegistry(
            [typeof(NetFieldGroup1), typeof(NetFieldGroup2), typeof(NetFieldGroupIgnore), typeof(ClassNetCache1), typeof(ClassNetCache2), typeof(ClassNetCacheIgnore), typeof(NetFieldGroupLinqExample)],
            ParseMode.Ignore);

        Assert.Equal(0, registry.RuntimeFallbackTypeCount);
        Assert.Equal(0, registry.RuntimeDynamicSetterCount);
        Assert.Equal(0, registry.LinqCache.RuntimeCompiledFactoryCount);

        Assert.True(registry.NetFieldGroups.TryGetValue("group1", out var groupInfo));
        Assert.True(groupInfo.Properties.TryGetValue("bField", out var bField));
        Assert.True(bField.UsesGeneratedSetter);

        var instance = new NetFieldGroup1();
        bField.SetMethod(instance, true);
        Assert.True(instance.bField);

        bField.SetMethod(instance, bField.DefaultValue);
        Assert.False(instance.bField);

        Assert.Equal(0, registry.RuntimeDynamicSetterCount);
    }
}
