using Unreal.Core.Models.Enums;

namespace Unreal.Core.Models;

/// <summary>
/// Replicated movement data of our RootComponent.
/// see https://github.com/EpicGames/UnrealEngine/blob/bf95c2cbc703123e08ab54e3ceccdd47e48d224a/Engine/Source/Runtime/Engine/Classes/Engine/EngineTypes.h#L3005
/// </summary>
public readonly record struct FRepMovement
{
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
    public bool bSimulatedPhysicSleep { get; init; }

    /// <summary>
    /// If set, additional physic data (angular velocity) will be replicated.
    /// </summary>
    public bool bRepPhysics { get; init; }

    /// <summary>
    /// If set, additional acceleration data will be replicated.
    /// </summary>
    public bool bRepAcceleration { get; init; }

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
    public VectorQuantization LocationQuantizationLevel { get; init; }

    /// <summary>
    /// Allows tuning the compression level for the replicated velocity vectors.
    /// </summary>
    public VectorQuantization VelocityQuantizationLevel { get; init; }

    /// <summary>
    /// Allows tuning the compression level for replicated rotation.
    /// </summary>
    public RotatorQuantization RotationQuantizationLevel { get; init; }
}
