namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Math/Vector.h#L29
/// </summary>
public sealed record FVector(double X, double Y, double Z)
{
    internal static readonly FVector ZeroBits1Scale1 = new(0, 0, 0) { Bits = 1, ScaleFactor = 1 };
    internal static readonly FVector ZeroBits1Scale10 = new(0, 0, 0) { Bits = 1, ScaleFactor = 10 };
    internal static readonly FVector ZeroBits1Scale100 = new(0, 0, 0) { Bits = 1, ScaleFactor = 100 };

    public int ScaleFactor { get; init; }
    public int Bits { get; init; }

    public override string ToString() => $"X: {X}, Y: {Y}, Z: {Z}";

    public float Size() => (float)Math.Sqrt(X * X + Y * Y + Z * Z);
    public double DistanceTo(FVector vector) => Math.Sqrt(DistanceSquared(vector));

    private double DistanceSquared(FVector vector) => Math.Pow(vector.X - X, 2) + Math.Pow(vector.Y - Y, 2) + Math.Pow(vector.Z - Z, 2);

    public static FVector operator -(FVector v1, FVector v2) => new(v1.X - v2.X, v1.Y - v2.Y, v1.Z - v2.Z);

    public bool Equals(FVector? other) =>
        other is not null && X == other.X && Y == other.Y && Z == other.Z;

    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
}
