using System.Runtime.CompilerServices;
using Unreal.Core.Models.Enums;

namespace Unreal.Core.Models;

/// <summary>
/// Replicated movement data of our RootComponent.
/// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Classes/Engine/EngineTypes.h#L3005
/// </summary>
public readonly record struct FRepMovement
{
    private readonly ushort _flags;

    private FRepMovement(ushort flags, FVector? linearVelocity, FVector? angularVelocity, FVector? location, FRotator? rotation, FVector? acceleration, uint serverFrame, uint serverPhysicsHandle)
    {
        _flags = flags;
        LinearVelocity = linearVelocity;
        AngularVelocity = angularVelocity;
        Location = location;
        Rotation = rotation;
        Acceleration = acceleration;
        ServerFrame = serverFrame;
        ServerPhysicsHandle = serverPhysicsHandle;
    }

    internal static FRepMovement CreateFast(
        FVector? location,
        FRotator? rotation,
        FVector? linearVelocity,
        FVector? angularVelocity,
        FVector? acceleration,
        bool simulatedPhysicSleep,
        bool repPhysics,
        bool repAcceleration,
        uint serverFrame,
        uint serverPhysicsHandle,
        VectorQuantization locationQuantizationLevel,
        VectorQuantization velocityQuantizationLevel,
        RotatorQuantization rotationQuantizationLevel)
    {
        ushort flags = (ushort)(
            (simulatedPhysicSleep ? 1 : 0) |
            (repPhysics ? 2 : 0) |
            (repAcceleration ? 4 : 0) |
            (((int)locationQuantizationLevel & 3) << 3) |
            (((int)velocityQuantizationLevel & 3) << 5) |
            (((int)rotationQuantizationLevel & 1) << 7));
        return new FRepMovement(flags, linearVelocity, angularVelocity, location, rotation, acceleration, serverFrame, serverPhysicsHandle);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort WithBit(int bit, bool value) =>
        value ? (ushort)(_flags | bit) : (ushort)(_flags & ~bit);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ushort WithTwoBits(int shift, int value) =>
        (ushort)((_flags & ~(3 << shift)) | ((value & 3) << shift));

    /// <summary>
    /// Velocity of component in world space
    /// </summary>
    public FVector? LinearVelocity { get; init; }

    /// <summary>
    /// Velocity of rotation for component
    /// </summary>
    public FVector? AngularVelocity { get; init; }

    /// <summary>
    /// Location in world space
    /// </summary>
    public FVector? Location { get; init; }

    /// <summary>
    /// Current rotation
    /// </summary>
    public FRotator? Rotation { get; init; }

    /// <summary>
    /// Acceleration of component in world space. Only valid if bRepAcceleration is set.
    /// </summary>
    public FVector? Acceleration { get; init; }

    /// <summary>
    /// If set, RootComponent should be sleeping.
    /// </summary>
    public bool bSimulatedPhysicSleep
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & 1) != 0;
        init => _flags = WithBit(1, value);
    }

    /// <summary>
    /// If set, additional physic data (angular velocity) will be replicated.
    /// </summary>
    public bool bRepPhysics
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & 2) != 0;
        init => _flags = WithBit(2, value);
    }

    /// <summary>
    /// If set, additional acceleration data will be replicated.
    /// </summary>
    public bool bRepAcceleration
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & 4) != 0;
        init => _flags = WithBit(4, value);
    }

    /// <summary>
    /// Server physics step
    /// </summary>
    public uint ServerFrame { get; init; }

    /// <summary>
    /// ID assigned by server used to ensure determinism by physics.
    /// </summary>
    public uint ServerPhysicsHandle { get; init; }

    /// <summary>
    /// Allows tuning the compression level for the replicated location vector.
    /// </summary>
    public VectorQuantization LocationQuantizationLevel
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (VectorQuantization)((_flags >> 3) & 3);
        init => _flags = WithTwoBits(3, (int)value);
    }

    /// <summary>
    /// Allows tuning the compression level for the replicated velocity vectors.
    /// </summary>
    public VectorQuantization VelocityQuantizationLevel
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (VectorQuantization)((_flags >> 5) & 3);
        init => _flags = WithTwoBits(5, (int)value);
    }

    /// <summary>
    /// Allows tuning the compression level for replicated rotation.
    /// </summary>
    public RotatorQuantization RotationQuantizationLevel
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (RotatorQuantization)((_flags >> 7) & 1);
        init => _flags = WithBit(128, value != RotatorQuantization.ByteComponents);
    }
}
