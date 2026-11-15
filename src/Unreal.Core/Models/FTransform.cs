namespace Unreal.Core.Models;

public sealed record FTransform
{
    /// <summary>
    /// Rotation of this transformation, as a quaternion.
    /// </summary>
    public FQuat? Rotation { get; init; }

    /// <summary>
    /// Translation of this transformation, as a vector.
    /// </summary>
    public FVector? Translation { get; init; }

    /// <summary>
    /// 3D scale (always applied in local space) as a vector.
    /// </summary>
    public FVector? Scale3D { get; init; }
}
