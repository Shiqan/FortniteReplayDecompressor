using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;
using Xunit;

namespace Unreal.Core.Test;

public class UnrealCoreServiceCollectionExtensionsTest
{
    [Fact]
    public void AddUnrealCore_RegistersExpectedServiceLifetimesAndOptions()
    {
        var services = new ServiceCollection();
        services.AddUnrealCore(options => options.ParseMode = ParseMode.Full);

        using var provider = services.BuildServiceProvider();

        var registry1 = provider.GetRequiredService<INetFieldTypeRegistry>();
        var registry2 = provider.GetRequiredService<INetFieldTypeRegistry>();
        var parser1 = provider.GetRequiredService<INetFieldParser>();
        var parser2 = provider.GetRequiredService<INetFieldParser>();
        var guidCache1 = provider.GetRequiredService<INetGuidCache>();
        var guidCache2 = provider.GetRequiredService<INetGuidCache>();
        var options = provider.GetRequiredService<IOptions<ReplayReaderOptions>>();

        Assert.Same(registry1, registry2);
        Assert.NotSame(parser1, parser2);
        Assert.NotSame(guidCache1, guidCache2);
        Assert.Equal(ParseMode.Full, options.Value.ParseMode);
    }

    [Fact]
    public void AddType_RegistersOnlyExplicitlyAddedType()
    {
        var services = new ServiceCollection();
        services
            .AddUnrealCore(options => options.ParseMode = ParseMode.Full)
            .AddType<NetFieldGroup1>();

        using var provider = services.BuildServiceProvider();
        var parser = provider.GetRequiredService<INetFieldParser>();

        Assert.True(parser.WillReadType("group1"));
        Assert.False(parser.WillReadType("group2"));
        Assert.False(parser.WillReadClassNetCache("classnetcache1"));
    }

    [Fact]
    public void AddTypes_RegistersExplicitTypeCollection()
    {
        var services = new ServiceCollection();
        services
            .AddUnrealCore(options => options.ParseMode = ParseMode.Full)
            .AddTypes(typeof(NetFieldGroup1), typeof(NetFieldGroup2), typeof(ClassNetCache1));

        using var provider = services.BuildServiceProvider();
        var parser = provider.GetRequiredService<INetFieldParser>();

        Assert.True(parser.WillReadType("group1"));
        Assert.True(parser.WillReadType("group2"));
        Assert.True(parser.WillReadClassNetCache("classnetcache1"));
        Assert.False(parser.WillReadClassNetCache("classnetcache2"));
    }

    [Fact]
    public void AddTypesFromAssemblyContaining_AndIgnoreExportGroup_FilterCorrectly()
    {
        var services = new ServiceCollection();
        services
            .AddUnrealCore(options => options.ParseMode = ParseMode.Full)
            .AddTypesFromAssemblyContaining<NetFieldParserTest>()
            .IgnoreExportGroup<NetFieldGroup2>();

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<INetFieldTypeRegistry>();
        var parser = provider.GetRequiredService<INetFieldParser>();

        Assert.Contains(typeof(NetFieldGroup2), registry.IgnoredTypes);
        Assert.True(parser.WillReadType("group1"));
        Assert.False(parser.WillReadType("group2"));
        Assert.False(parser.WillReadType("ignore"));
    }

    [Fact]
    public void AddTypes_RejectsUnsupportedTypeWithClearArgumentException()
    {
        var services = new ServiceCollection();
        services.AddUnrealCore();

        var exception = Assert.Throws<ArgumentException>(() => services.AddType(typeof(string)));
        Assert.Contains(nameof(INetFieldExportGroup), exception.Message);
    }
}
