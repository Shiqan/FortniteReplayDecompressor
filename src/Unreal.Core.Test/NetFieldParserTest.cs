using Unreal.Core.Attributes;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;
using Xunit;

namespace Unreal.Core.Test;

[NetFieldExportGroup("group1", minimalParseMode: ParseMode.Minimal)]
public class NetFieldGroup1 : INetFieldExportGroup
{
    [NetFieldExport("bField", RepLayoutCmdType.PropertyBool)]
    public bool bField { get; set; }

    [NetFieldExport("ItemDefinitionField", RepLayoutCmdType.Property)]
    public ItemDefinition? ItemDefinitionField { get; set; }

    [NetFieldExport("VectorField", RepLayoutCmdType.PropertyVector)]
    public FVector? VectorField { get; set; }

    [NetFieldExport("QuatField", RepLayoutCmdType.PropertyQuat)]
    public FQuat? QuatField { get; set; }

    [NetFieldExport("PlaneField", RepLayoutCmdType.PropertyPlane)]
    public FPlane? PlaneField { get; set; }

    [NetFieldExport("WeakObjectField", RepLayoutCmdType.PropertyWeakObject)]
    public uint? WeakObjectField { get; set; }

    [NetFieldExport("InterfaceField", RepLayoutCmdType.PropertyInterface)]
    public uint? InterfaceField { get; set; }

    [NetFieldExport("ArrayField", RepLayoutCmdType.DynamicArray)]
    public ItemDefinition[]? ArrayField { get; set; }

    [NetFieldExport("ShortArrayField", RepLayoutCmdType.DynamicArray)]
    public short[]? ShortArrayField { get; set; }

    [NetFieldExport("PlaneArrayField", RepLayoutCmdType.DynamicArray)]
    public FPlane[]? PlaneArrayField { get; set; }
}

[NetFieldExportGroup("group2", minimalParseMode: ParseMode.Full)]
public class NetFieldGroup2 : INetFieldExportGroup
{
}

[NetFieldExportGroup("ignore", minimalParseMode: ParseMode.Ignore)]
public class NetFieldGroupIgnore : INetFieldExportGroup
{
}

[NetFieldExportClassNetCache("classnetcache1", minimalParseMode: ParseMode.Minimal)]
public class ClassNetCache1
{
    [NetFieldExportRPC("DefaultRPCProperty", "path-DefaultRPCProperty")]
    public object? DefaultRPCProperty { get; set; }

    [NetFieldExportRPC("RPCPropertyWithChecksum", "path-RPCPropertyWithChecksum", enablePropertyChecksum: false)]
    public object? RPCPropertyWithoutChecksum { get; set; }

    [NetFieldExportRPC("FunctionRPCProperty", "path-FunctionRPCProperty", isFunction: true)]
    public object? FunctionRPCProperty { get; set; }

    [NetFieldExportRPC("CustomRPCProperty", "path-CustomRPCProperty", customStruct: true)]
    public int CustomRPCProperty { get; set; }
}

[NetFieldExportClassNetCache("classnetcache2", minimalParseMode: ParseMode.Full)]
public class ClassNetCache2
{
}

[NetFieldExportClassNetCache("classnetcacheignore", minimalParseMode: ParseMode.Ignore)]
public class ClassNetCacheIgnore
{
}

public class NetFieldParserTest
{
    [Fact]
    public void WillReadTypesOnMinimalTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Minimal, typeof(NetFieldParserTest).Assembly);

        Assert.True(parser.WillReadType("group1"));
        Assert.False(parser.WillReadType("group2"));
        Assert.False(parser.WillReadType("ignore"));
    }

    [Fact]
    public void WillReadTypesOnFullTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        Assert.True(parser.WillReadType("group1"));
        Assert.True(parser.WillReadType("group2"));
        Assert.False(parser.WillReadType("ignore"));
    }

    [Fact]
    public void WillReadClassNetCacheOnMinimalTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Minimal, typeof(NetFieldParserTest).Assembly);

        Assert.True(parser.WillReadClassNetCache("classnetcache1"));
        Assert.False(parser.WillReadClassNetCache("classnetcache2"));
        Assert.False(parser.WillReadClassNetCache("classnetcacheignore"));
    }

    [Fact]
    public void WillReadClassNetCacheOnFullTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        Assert.True(parser.WillReadClassNetCache("classnetcache1"));
        Assert.True(parser.WillReadClassNetCache("classnetcache2"));
        Assert.False(parser.WillReadClassNetCache("classnetcacheignore"));
    }

    [Fact]
    public void TryGetClassNetCachePropertyTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var result = parser.TryGetClassNetCacheProperty("DefaultRPCProperty", "classnetcache1", out var info);
        Assert.True(result);
        Assert.Equal("DefaultRPCProperty", info.Name);
        Assert.Equal("path-DefaultRPCProperty", info.PathName);
        Assert.True(info.EnablePropertyChecksum);
        Assert.False(info.IsCustomStruct);
        Assert.False(info.IsFunction);

        result = parser.TryGetClassNetCacheProperty("RPCPropertyWithChecksum", "classnetcache1", out info);
        Assert.True(result);
        Assert.Equal("RPCPropertyWithChecksum", info.Name);
        Assert.Equal("path-RPCPropertyWithChecksum", info.PathName);
        Assert.False(info.EnablePropertyChecksum);
        Assert.False(info.IsCustomStruct);
        Assert.False(info.IsFunction);

        result = parser.TryGetClassNetCacheProperty("FunctionRPCProperty", "classnetcache1", out info);
        Assert.True(result);
        Assert.Equal("FunctionRPCProperty", info.Name);
        Assert.Equal("path-FunctionRPCProperty", info.PathName);
        Assert.True(info.EnablePropertyChecksum);
        Assert.False(info.IsCustomStruct);
        Assert.True(info.IsFunction);

        result = parser.TryGetClassNetCacheProperty("CustomRPCProperty", "classnetcache1", out info);
        Assert.True(result);
        Assert.Equal("CustomRPCProperty", info.Name);
        Assert.Equal("path-CustomRPCProperty", info.PathName);
        Assert.True(info.EnablePropertyChecksum);
        Assert.True(info.IsCustomStruct);
        Assert.False(info.IsFunction);
        Assert.True(parser.TryGetClassNetCachePropertyInfo("CustomRPCProperty", "classnetcache1", out var internalInfo));
        Assert.Equal(typeof(int), internalInfo!.PropertyInfo.PropertyType);
    }

    [Fact]
    public void TryGetClassNetCachePropertyDoesNotThrowTest()
    {
        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var result = parser.TryGetClassNetCacheProperty("doesnotexist", "classnetcache1", out var info);
        Assert.False(result);

        result = parser.TryGetClassNetCacheProperty("doesnotexist", "classnetcache3", out info);
        Assert.False(result);
    }

    [Fact]
    public void ReadBooleanFieldTest()
    {
        var reader = new NetBitReader(new byte[] { 0x01 }, 1);
        var export = new NetFieldExport()
        {
            Handle = 0,
            Name = "bField"

        };
        var group = new NetFieldExportGroup()
        {
            PathName = "group1",
            NetFieldExportsLength = 1,
            NetFieldExports = new NetFieldExport[] { export },
            PathNameIndex = 1
        };

        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var data = parser.CreateType(group.PathName);
        Assert.NotNull(data);
        parser.ReadField(data, export, export.Handle, group, reader);
        Assert.True(reader.AtEnd());
        Assert.False(reader.IsError);
        Assert.True(((NetFieldGroup1)data).bField);
    }

    [Fact]
    public void ReadGuidFieldTest()
    {
        var reader = new NetBitReader(new byte[] { 0x87, 0x04 });
        var export = new NetFieldExport()
        {
            Handle = 0,
            Name = "ItemDefinitionField"
        };

        var group = new NetFieldExportGroup()
        {
            PathName = "group1",
            NetFieldExportsLength = 1,
            NetFieldExports = new NetFieldExport[] { export },
            PathNameIndex = 1
        };

        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var data = parser.CreateType(group.PathName);
        Assert.NotNull(data);
        parser.ReadField(data, export, export.Handle, group, reader);
        Assert.True(reader.AtEnd());
        Assert.False(reader.IsError);
        Assert.NotNull(((NetFieldGroup1)data).ItemDefinitionField);
        Assert.True(((NetFieldGroup1)data).ItemDefinitionField!.IsValid());
        Assert.Equal(323u, ((NetFieldGroup1)data).ItemDefinitionField!.Value);
    }

    [Fact]
    public void ReadVectorFieldTest()
    {
        var reader = new NetBitReader(new byte[] { 0x01, 0x0B, 0xC7, 0x47, 0x8A, 0x26, 0xA7, 0xC7, 0x00, 0x80, 0x71, 0xC5 }, 96)
        {
            NetworkVersion = NetworkVersionHistory.HISTORY_CHARACTER_MOVEMENT_NOINTERP,
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_CLASSNETCACHE_FULLNAME
        };

        var export = new NetFieldExport()
        {
            Handle = 0,
            Name = "VectorField"
        };

        var group = new NetFieldExportGroup()
        {
            PathName = "group1",
            NetFieldExportsLength = 1,
            NetFieldExports = new NetFieldExport[] { export },
            PathNameIndex = 1
        };

        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var data = parser.CreateType(group.PathName);
        Assert.NotNull(data);
        parser.ReadField(data, export, export.Handle, group, reader);
        Assert.True(reader.AtEnd());
        Assert.False(reader.IsError);
        Assert.NotNull(((NetFieldGroup1)data).VectorField);
        Assert.Equal(-3864, ((NetFieldGroup1)data).VectorField!.Z);
    }


    [Fact]
    public void ReadArrayFieldTest()
    {
        var reader = new NetBitReader(new byte[] {
            0x0C, 0x02, 0x6F, 0x02, 0x20, 0xD7, 0x08, 0x00, 0x04, 0x6F, 0x02, 0x20, 0xDF, 0x08, 0x00,
            0x06, 0x6F, 0x02, 0x20, 0xE7, 0x08, 0x00, 0x08, 0x6F, 0x02, 0x20, 0xEF, 0x08, 0x00, 0x0A,
            0x6F, 0x02, 0x20, 0x8F, 0x06, 0x00, 0x0C, 0x6F, 0x02, 0x20, 0xF7, 0x08, 0x00, 0x00 }, 352)
        {
            NetworkVersion = NetworkVersionHistory.HISTORY_CHARACTER_MOVEMENT_NOINTERP,
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_CLASSNETCACHE_FULLNAME
        };

        var export = new NetFieldExport()
        {
            Handle = 0,
            Name = "ArrayField"
        };

        var group = new NetFieldExportGroup()
        {
            PathName = "group1",
            NetFieldExportsLength = 183,
            NetFieldExports = new NetFieldExport[183],
            PathNameIndex = 1
        };
        group.NetFieldExports[182] = export;

        var guidCache = new NetGuidCache();
        var parser = new NetFieldParser(guidCache, ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var data = parser.CreateType(group.PathName);
        Assert.NotNull(data);
        parser.ReadField(data, export, export.Handle, group, reader);
        Assert.True(reader.AtEnd());
        Assert.False(reader.IsError);
        Assert.NotNull(((NetFieldGroup1)data).ArrayField);
        Assert.Equal(6, ((NetFieldGroup1)data).ArrayField!.Length);
    }

    [Fact]
    public void ReadPropertyQuatFieldTest()
    {
        // Serialized FQuat with X=0, Y=0, Z=0.5f => W reconstructed to sqrt(0.75)
        var rawBytes = new byte[12];
        BitConverter.TryWriteBytes(rawBytes.AsSpan(0, 4), 0.0f);
        BitConverter.TryWriteBytes(rawBytes.AsSpan(4, 4), 0.0f);
        BitConverter.TryWriteBytes(rawBytes.AsSpan(8, 4), 0.5f);
        var reader = new NetBitReader(rawBytes);

        var export = new NetFieldExport
        {
            Handle = 0,
            Name = "QuatField"
        };

        var group = new NetFieldExportGroup
        {
            PathName = "group1",
            NetFieldExportsLength = 1,
            NetFieldExports = [export],
            PathNameIndex = 1
        };

        var parser = new NetFieldParser(new NetGuidCache(), ParseMode.Full, typeof(NetFieldParserTest).Assembly);
        var data = (NetFieldGroup1)parser.CreateType(group.PathName)!;

        Assert.True(parser.ReadField(data, export, export.Handle, group, reader));
        Assert.True(reader.AtEnd());
        Assert.False(reader.IsError);
        Assert.NotNull(data.QuatField);
        Assert.Equal(0.5f, data.QuatField.Z);
        Assert.Equal(MathF.Sqrt(0.75f), data.QuatField.W, precision: 5);
    }

    [Fact]
    public void ReadPrimitiveShortArrayFieldTest()
    {
        // DynamicArray: count=1 (packed 0x02), index=1 -> 0 (packed 0x02), handle=1 -> 0 (packed 0x02), numBits=16 (packed 0x20), value=42 (0x2A, 0x00), handleTerm=0x00, arrayTerm=0x00
        var rawBytes = new byte[] { 0x02, 0x02, 0x02, 0x20, 0x2A, 0x00, 0x00, 0x00 };
        var reader = new NetBitReader(rawBytes);

        var export = new NetFieldExport
        {
            Handle = 0,
            Name = "ShortArrayField"
        };

        var group = new NetFieldExportGroup
        {
            PathName = "group1",
            NetFieldExportsLength = 1,
            NetFieldExports = [export],
            PathNameIndex = 1
        };

        var parser = new NetFieldParser(new NetGuidCache(), ParseMode.Full, typeof(NetFieldParserTest).Assembly);
        var data = (NetFieldGroup1)parser.CreateType(group.PathName)!;

        Assert.True(parser.ReadField(data, export, export.Handle, group, reader));
        Assert.False(reader.IsError);
        Assert.Equal([42], data.ShortArrayField);
    }

    [Fact]
    public void ReadPropertyPlaneWeakObjectAndInterfaceFieldsTest()
    {
        var parser = new NetFieldParser(new NetGuidCache(), ParseMode.Full, typeof(NetFieldParserTest).Assembly);

        var planeExport = new NetFieldExport { Handle = 0, Name = "PlaneField" };
        var weakExport = new NetFieldExport { Handle = 1, Name = "WeakObjectField" };
        var ifaceExport = new NetFieldExport { Handle = 2, Name = "InterfaceField" };
        var planeArrayExport = new NetFieldExport { Handle = 3, Name = "PlaneArrayField" };
        var group = new NetFieldExportGroup
        {
            PathName = "group1",
            NetFieldExportsLength = 4,
            NetFieldExports = [planeExport, weakExport, ifaceExport, planeArrayExport],
            PathNameIndex = 1
        };

        var data = (NetFieldGroup1)parser.CreateType(group.PathName)!;

        // PlaneField (pre-LWC: 4 floats)
        var planeBytes = new byte[16];
        BitConverter.TryWriteBytes(planeBytes.AsSpan(0, 4), 1.0f);
        BitConverter.TryWriteBytes(planeBytes.AsSpan(4, 4), 2.0f);
        BitConverter.TryWriteBytes(planeBytes.AsSpan(8, 4), 3.0f);
        BitConverter.TryWriteBytes(planeBytes.AsSpan(12, 4), 4.0f);
        var planeReader = new NetBitReader(planeBytes)
        {
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_CLASSNETCACHE_FULLNAME
        };
        Assert.True(parser.ReadField(data, planeExport, planeExport.Handle, group, planeReader));
        Assert.True(planeReader.AtEnd());
        Assert.False(planeReader.IsError);
        Assert.Equal(new FPlane(1.0, 2.0, 3.0, 4.0), data.PlaneField);

        // PlaneField (LWC: 4 doubles)
        var lwcPlaneBytes = new byte[32];
        BitConverter.TryWriteBytes(lwcPlaneBytes.AsSpan(0, 8), 5.5);
        BitConverter.TryWriteBytes(lwcPlaneBytes.AsSpan(8, 8), -6.25);
        BitConverter.TryWriteBytes(lwcPlaneBytes.AsSpan(16, 8), 7.75);
        BitConverter.TryWriteBytes(lwcPlaneBytes.AsSpan(24, 8), -8.5);
        var lwcPlaneReader = new NetBitReader(lwcPlaneBytes)
        {
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT
        };
        Assert.True(parser.ReadField(data, planeExport, planeExport.Handle, group, lwcPlaneReader));
        Assert.True(lwcPlaneReader.AtEnd());
        Assert.False(lwcPlaneReader.IsError);
        Assert.Equal(new FPlane(5.5, -6.25, 7.75, -8.5), data.PlaneField);

        // WeakObjectField (packed uint 323)
        var weakReader = new NetBitReader([0x87, 0x04]);
        Assert.True(parser.ReadField(data, weakExport, weakExport.Handle, group, weakReader));
        Assert.True(weakReader.AtEnd());
        Assert.False(weakReader.IsError);
        Assert.Equal(323u, data.WeakObjectField);

        // InterfaceField (packed uint 323)
        var ifaceReader = new NetBitReader([0x87, 0x04]);
        Assert.True(parser.ReadField(data, ifaceExport, ifaceExport.Handle, group, ifaceReader));
        Assert.True(ifaceReader.AtEnd());
        Assert.False(ifaceReader.IsError);
        Assert.Equal(323u, data.InterfaceField);

        // PlaneArrayField (DynamicArray of 1 pre-LWC FPlane: 128 bits = packed 0x80, 0x02)
        // count=1 (0x02), index=1->0 (0x02), handle=4->3 (0x08), numBits=128 (0x80, 0x02), 16 plane bytes, handleTerm=0x00, arrayTerm=0x00
        var arrayBytes = new byte[4 + 1 + 16 + 2];
        arrayBytes[0] = 0x02; // count = 1
        arrayBytes[1] = 0x02; // index = 1 (0)
        arrayBytes[2] = 0x08; // handle = 4 (3)
        arrayBytes[3] = 0x01; // numBits = 128 (low 7 bits = 0 with continuation bit 1 => 0x01, next byte = 1 << 1 => 0x02)
        arrayBytes[4] = 0x02;
        BitConverter.TryWriteBytes(arrayBytes.AsSpan(5, 4), 1.0f);
        BitConverter.TryWriteBytes(arrayBytes.AsSpan(9, 4), 2.0f);
        BitConverter.TryWriteBytes(arrayBytes.AsSpan(13, 4), 3.0f);
        BitConverter.TryWriteBytes(arrayBytes.AsSpan(17, 4), 4.0f);
        arrayBytes[21] = 0x00;
        arrayBytes[22] = 0x00;

        var arrayReader = new NetBitReader(arrayBytes)
        {
            EngineNetworkVersion = EngineNetworkVersionHistory.HISTORY_CLASSNETCACHE_FULLNAME
        };
        Assert.True(parser.ReadField(data, planeArrayExport, planeArrayExport.Handle, group, arrayReader));
        Assert.False(arrayReader.IsError);
        Assert.NotNull(data.PlaneArrayField);
        Assert.Equal([new FPlane(1.0, 2.0, 3.0, 4.0)], data.PlaneArrayField);
    }
}
