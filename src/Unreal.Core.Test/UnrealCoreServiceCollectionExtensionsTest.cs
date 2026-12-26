using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Unreal.Core.Attributes;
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

    [Fact]
    public void AddTypesFromAssemblies_AndIgnoreExportGroups_WorkAcrossOverloads()
    {
        var services = new ServiceCollection();
        Assembly[] assemblies = [typeof(NetFieldParserTest).Assembly];

        services
            .AddUnrealCore(options => options.ParseMode = ParseMode.Full)
            .AddTypesFromAssemblies(assemblies)
            .AddTypesFromAssemblies((IEnumerable<Assembly>)assemblies)
            .AddType<TestPrefixGroup>()
            .IgnoreExportGroups(typeof(NetFieldGroup1), typeof(NetFieldGroup2));

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<INetFieldTypeRegistry>();

        Assert.Contains(typeof(TestPrefixGroup), registry.RegisteredTypes);
        Assert.Contains(typeof(FDateTime), registry.PropertyTypes);
        Assert.Contains(typeof(NetFieldGroup1), registry.IgnoredTypes);
        Assert.Contains(typeof(NetFieldGroup2), registry.IgnoredTypes);
        Assert.False(registry.WillReadType("group1"));
        Assert.False(registry.WillReadType("group2"));
        Assert.True(registry.WillReadType("/Script/Test/Prefix_123"));
        Assert.True(registry.WillReadClassNetCache("classnetcache1"));
        Assert.False(registry.WillReadClassNetCache("nonexistent_classnetcache"));
    }

    [Fact]
    public void RegistryAndReaderOptions_SupportDirectFluentConfiguration()
    {
        var registryOptions = new NetFieldRegistryOptions()
            .AddType<NetFieldGroup1>()
            .AddTypesFromAssemblies([typeof(FDateTime).Assembly]);

        var readerOptions = new ReplayReaderOptions()
            .IgnoreExportGroup<NetFieldGroup2>()
            .IgnoreExportGroups((IEnumerable<Type>)[typeof(NetFieldGroup1)]);

        Assert.Contains(typeof(NetFieldGroup1), registryOptions.RegisteredTypes);
        Assert.Contains(typeof(FDateTime), registryOptions.RegisteredTypes);
        Assert.Contains(typeof(NetFieldGroup1), readerOptions.IgnoredExportGroups);
        Assert.Contains(typeof(NetFieldGroup2), readerOptions.IgnoredExportGroups);
    }

    [Fact]
    public void IgnoreExportGroup_RejectsUnsupportedTypeWithClearArgumentException()
    {
        var services = new ServiceCollection();
        services.AddUnrealCore();

        var exception = Assert.Throws<ArgumentException>(() => services.IgnoreExportGroup(typeof(string)));
        Assert.Contains(nameof(INetFieldExportGroup), exception.Message);
    }

    [Fact]
    public void IgnoreExportGroupsEnumerable_ExcludesAllProvidedTypes()
    {
        var services = new ServiceCollection();
        services
            .AddUnrealCore(options => options.ParseMode = ParseMode.Full)
            .AddTypesFromAssemblyContaining<NetFieldParserTest>()
            .IgnoreExportGroups((IEnumerable<Type>)[typeof(NetFieldGroup1), typeof(NetFieldGroup2)]);

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<INetFieldTypeRegistry>();

        Assert.False(registry.WillReadType("group1"));
        Assert.False(registry.WillReadType("group2"));
    }

    [NetFieldExportGroupPrefix("/Script/Test/Prefix_", minimalParseMode: ParseMode.Normal)]
    private sealed class TestPrefixGroup : INetFieldExportGroup
    {
        [NetFieldExport("Value", RepLayoutCmdType.PropertyInt)]
        public int Value { get; set; }
    }
}
