namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Math/Vector2D.h#L17
/// </summary>
public sealed record FVector2D(float X, float Y)
{
    public override string ToString() => $"X: {X}, Y: {Y}";
}
