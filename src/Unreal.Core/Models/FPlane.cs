namespace Unreal.Core.Models;

/// <summary>
/// Represents a 3D plane defined by a normal vector (<see cref="X"/>, <see cref="Y"/>, <see cref="Z"/>) and distance component (<see cref="W"/>).
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Math/Plane.h
/// </summary>
public sealed record FPlane(double X, double Y, double Z, double W)
{
    public override string ToString() => $"X: {X}, Y: {Y}, Z: {Z}, W: {W}";
}
