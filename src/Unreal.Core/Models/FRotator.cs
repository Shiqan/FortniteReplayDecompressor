using System.Runtime.CompilerServices;

namespace Unreal.Core.Models;

/// <summary>
/// see https://github.com/EpicGames/UnrealEngine/blob/70bc980c6361d9a7d23f6d23ffe322a2d6ef16fb/Engine/Source/Runtime/Core/Public/Math/Rotator.h#L18
/// </summary>
public sealed record FRotator(float Pitch, float Yaw, float Roll)
{
    internal static readonly FRotator Zero = new(0, 0, 0);
    private static readonly FRotator[] YawOnly = CreateYawTable();

    private static FRotator[] CreateYawTable()
    {
        var table = new FRotator[360];
        table[0] = Zero;
        for (var i = 1; i < table.Length; i++)
        {
            table[i] = new FRotator(0, i, 0);
        }

        return table;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static FRotator FromInts(int pitch, int yaw, int roll) =>
        (pitch | roll) == 0 && (uint)yaw < 360u ? YawOnly[yaw] : new FRotator(pitch, yaw, roll);

    public override string ToString() => $"Pitch: {Pitch}, Yaw: {Yaw}, Roll: {Roll}";
}
