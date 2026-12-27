using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace Unreal.Core;

/// <summary>
/// A <see cref="BitReader"/> used for reading everything related to RepLayout.
/// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/CoreUObject/Public/UObject/CoreNet.h#L303
/// </summary>
public sealed class NetBitReader : BitReader
{
    private NetworkReplayVersion? _cachedRepVersion;
    private RotatorQuantization _cachedDefaultRotationQuantization;

    public NetBitReader() : base() { }
    public NetBitReader(byte[] input) : base(input) { }
    public NetBitReader(byte[] input, int bitCount) : base(input, bitCount) { }
    public NetBitReader(ReadOnlySpan<byte> input) : base(input.ToArray()) { }
    public NetBitReader(ReadOnlySpan<byte> input, int bitCount) : base(input.ToArray(), bitCount) { }

    public int SerializePropertyInt() => ReadInt32();

    public uint SerializePropertyUInt32() => ReadUInt32();

    public uint SerializePropertyUInt16() => ReadUInt16();

    public ulong SerializePropertyUInt64() => ReadUInt64();

    public float SerializePropertyFloat() => ReadSingle();

    public double SerializePropertyDouble() => ReadDouble();

    public string SerializePropertyName() => ReadFName();

    public string SerializePropertyString() => ReadFString();


    public FRepMovement SerializeDefaultRepMovement()
    {
        var repVersion = NetworkReplayVersion;
        if (!ReferenceEquals(_cachedRepVersion, repVersion))
        {
            _cachedRepVersion = repVersion;
            _cachedDefaultRotationQuantization = (repVersion != null
                && (repVersion.Changelist >= 54618515u
                    || (repVersion.Branch?.Contains("+Release-41.") ?? false)))
                ? RotatorQuantization.ShortComponents
                : RotatorQuantization.ByteComponents;
        }

        return SerializeRepMovement(rotationQuantizationLevel: _cachedDefaultRotationQuantization);
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Classes/Engine/EngineTypes.h#L3074
    /// see https://github.com/EpicGames/UnrealEngine/blob/41caf70e76701a52b935fc1495c7992e41486f86/Engine/Source/Runtime/Engine/Private/Engine/ReplicatedState.cpp#L63
    /// </summary>
    public FRepMovement SerializeRepMovement(
        VectorQuantization locationQuantizationLevel = VectorQuantization.RoundTwoDecimals,
        RotatorQuantization rotationQuantizationLevel = RotatorQuantization.ByteComponents,
        VectorQuantization velocityQuantizationLevel = VectorQuantization.RoundWholeNumber)
    {
        bool bSimulatedPhysicSleep;
        bool bRepPhysics;
        bool bRepServerFrame = false;
        bool bRepServerHandle = false;

        if (EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_REPMOVE_SERVERFRAME_AND_HANDLE
            && EngineNetworkVersion != EngineNetworkVersionHistory.HISTORY_21_AND_VIEWPITCH_ONLY_DO_NOT_USE)
        {
            if (TryReadFourBitsFast(out var flags4))
            {
                bSimulatedPhysicSleep = (flags4 & 1u) != 0;
                bRepPhysics = (flags4 & 2u) != 0;
                bRepServerFrame = (flags4 & 4u) != 0;
                bRepServerHandle = (flags4 & 8u) != 0;
            }
            else
            {
                bSimulatedPhysicSleep = ReadBit();
                bRepPhysics = ReadBit();
                bRepServerFrame = ReadBit();
                bRepServerHandle = ReadBit();
            }
        }
        else
        {
            bSimulatedPhysicSleep = ReadBit();
            bRepPhysics = ReadBit();
        }

        var location = SerializePropertyQuantizedVector(locationQuantizationLevel);
        var rotation = rotationQuantizationLevel == RotatorQuantization.ByteComponents ? ReadRotation() : ReadRotationShort();
        var linearVelocity = SerializePropertyQuantizedVector(velocityQuantizationLevel);

        FVector? angularVelocity = bRepPhysics
            ? SerializePropertyQuantizedVector(velocityQuantizationLevel)
            : null;

        uint serverFrame = bRepServerFrame ? ReadIntPacked() : 0;
        uint serverPhysicsHandle = bRepServerHandle ? ReadIntPacked() : 0;

        bool bRepAcceleration = false;
        FVector? acceleration = null;
        if (EngineNetworkVersion >= EngineNetworkVersionHistory.RepMoveOptionalAcceleration)
        {
            bRepAcceleration = ReadBit();
            if (bRepAcceleration)
            {
                acceleration = SerializePropertyQuantizedVector(velocityQuantizationLevel);
            }
        }

        return FRepMovement.CreateFast(
            location,
            rotation,
            linearVelocity,
            angularVelocity,
            acceleration,
            bSimulatedPhysicSleep,
            bRepPhysics,
            bRepAcceleration,
            serverFrame,
            serverPhysicsHandle,
            locationQuantizationLevel,
            velocityQuantizationLevel,
            rotationQuantizationLevel);
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/Core/Private/Math/UnrealMath.cpp#L57
    /// </summary>
    public FVector SerializePropertyVector() => ReadFVector();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/Core/Private/Math/UnrealMath.cpp#L65
    /// </summary>
    public FVector2D SerializePropertyVector2D() => new(ReadSingle(), ReadSingle());

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/c920e8b7d7b2d8c7168bebd63b4cd32cba422d49/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L2044
    /// </summary>
    public FVector SerializePropertyVectorNormal() => new(ReadFixedCompressedFloat(1, 16), ReadFixedCompressedFloat(1, 16), ReadFixedCompressedFloat(1, 16));

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/c920e8b7d7b2d8c7168bebd63b4cd32cba422d49/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L1954
    /// </summary>
    public FVector SerializePropertyVector10() => ReadPackedVector(10, 24);

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/c920e8b7d7b2d8c7168bebd63b4cd32cba422d49/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L2000
    /// </summary>
    public FVector SerializePropertyVector100() => ReadPackedVector(100, 30);

    /// <summary>
    /// Serializes an <see cref="FPlane"/> (<c>X</c>, <c>Y</c>, <c>Z</c>, <c>W</c>), using 32-bit floats before LWC and 64-bit doubles starting with <see cref="EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT"/>.
    /// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Math/Plane.h
    /// </summary>
    public FPlane SerializePropertyPlane()
    {
        var vector = ReadFVector();
        var w = EngineNetworkVersion >= EngineNetworkVersionHistory.HISTORY_PACKED_VECTOR_LWC_SUPPORT
            ? ReadDouble()
            : ReadSingle();
        return new FPlane(vector.X, vector.Y, vector.Z, w);
    }

    [Obsolete("Use SerializePropertyPlane() instead.")]
    public void SerializPropertyPlane() => _ = SerializePropertyPlane();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/099c2469b494de4752e9d63535767bb9fcc90d16/Engine/Source/Runtime/Core/Private/Math/UnrealMath.cpp#L832
    /// </summary>
    public FQuat SerializePropertyQuat()
    {
        var quat = new FQuat();
        quat.Serialize(this);
        return quat;
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/c920e8b7d7b2d8c7168bebd63b4cd32cba422d49/Engine/Source/Runtime/Engine/Classes/Engine/NetSerialization.h#L1821
    /// </summary>
    public float ReadFixedCompressedFloat(int maxValue, int numBits)
    {
        var maxBitValue = (1 << (numBits - 1)) - 1;
        var bias = (1 << (numBits - 1));
        var serIntMax = (1 << (numBits - 0));

        var delta = ReadSerializedInt(serIntMax);
        float unscaledValue = (int)delta - bias;

        if (maxValue > maxBitValue)
        {
            var invScale = maxValue / (float)maxBitValue;

            return unscaledValue * invScale;
        }
        else
        {
            var scale = maxBitValue / (float)maxValue;
            var invScale = 1f / scale;

            return unscaledValue * invScale;
        }
    }

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/c920e8b7d7b2d8c7168bebd63b4cd32cba422d49/Engine/Source/Runtime/Core/Private/Math/UnrealMath.cpp#L72
    /// </summary>
    public FRotator SerializePropertyRotator() => ReadRotationShort();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/CoreUObject/Private/UObject/PropertyByte.cpp#L83
    /// </summary>
    public int SerializePropertyByte(int enumMaxValue) =>
        //Ar.SerializeBits( Data, Enum ? FMath::CeilLogTwo(Enum->GetMaxEnumValue()) : 8 );
        ReadBitsToInt(enumMaxValue > 0 ? (int)Math.Ceiling(Math.Log2(enumMaxValue)) : 8);

    public int SerializePropertyByte() => ReadByte();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/CoreUObject/Private/UObject/PropertyBool.cpp#L331
    /// </summary>
    public bool SerializePropertyBool() => ReadBit();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/CoreUObject/Private/UObject/PropertyBool.cpp#L331
    /// </summary>
    public bool SerializePropertyNativeBool() => ReadBit();

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/CoreUObject/Private/UObject/EnumProperty.cpp#L142
    /// </summary>
    public int SerializePropertyEnum() => ReadBitsToInt(GetBitsLeft());// Ar.SerializeBits(Data, FMath::CeilLogTwo64(Enum->GetMaxEnumValue()));

    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/CoreUObject/Private/UObject/PropertyBaseObject.cpp#L84
    /// </summary>
    public uint SerializePropertyObject() =>
        //InternalLoadObject(); // TODO make available in archive
        ReadIntPacked();

    /// <summary>
    /// Serializes a weak object reference (<c>FWeakObjectProperty</c>) as a packed network GUID, matching <see cref="SerializePropertyObject"/>.
    /// </summary>
    public uint SerializePropertyWeakObject() => SerializePropertyObject();

    /// <summary>
    /// Serializes an interface property (<c>FInterfaceProperty</c>) object reference as a packed network GUID, matching <see cref="SerializePropertyObject"/>.
    /// </summary>
    public uint SerializePropertyInterface() => SerializePropertyObject();


    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Classes/Engine/EngineTypes.h#L3047
    /// </summary>
    public FVector SerializePropertyQuantizedVector(VectorQuantization quantizationLevel = VectorQuantization.RoundWholeNumber) => quantizationLevel switch
    {
        VectorQuantization.RoundTwoDecimals => ReadPackedVector(100, 30),
        VectorQuantization.RoundOneDecimal => ReadPackedVector(10, 27),
        _ => ReadPackedVector(1, 24),
    };


    /// <summary>
    /// see https://github.com/EpicGames/UnrealEngine/blob/5677c544747daa1efc3b5ede31642176644518a6/Engine/Source/Runtime/Engine/Private/OnlineReplStructs.cpp#L209
    /// </summary>
    public string SerializePropertyNetId()
    {
        // Use highest value for type for other (out of engine) oss type
        const byte typeHashOther = 31;

        var encodingFlags = ReadByteAsEnum<UniqueIdEncodingFlags>();
        var encoded = false;
        if (encodingFlags.HasFlag(UniqueIdEncodingFlags.IsEncoded))
        {
            encoded = true;
            if (encodingFlags.HasFlag(UniqueIdEncodingFlags.IsEmpty))
            {
                // empty cleared out unique id
                return "";
            }
        }

        // Non empty and hex encoded
        var typeHash = ((int)(encodingFlags & UniqueIdEncodingFlags.TypeMask)) >> 3;
        if (typeHash == 0)
        {
            // If no type was encoded, assume default
            //TypeHash = UOnlineEngineInterface::Get()->GetReplicationHashForSubsystem(UOnlineEngineInterface::Get()->GetDefaultOnlineSubsystemName());
            return "NULL";
        }

        var bValidTypeHash = typeHash != 0;
        string typeString;
        if (typeHash == typeHashOther)
        {
            typeString = ReadFString();
            if (typeString == UnrealNames.None.ToString())
            {
                bValidTypeHash = false;
            }
        }

        if (bValidTypeHash)
        {
            if (encoded)
            {
                var encodedSize = ReadByte();
                return ReadBytesToString(encodedSize);
            }
            else
            {
                return ReadFString();
            }
        }

        return "";
    }
}
