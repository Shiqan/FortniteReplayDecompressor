namespace FortniteReplayReader.Models.Events;

public sealed class Stats : BaseEvent
{
    public uint Unknown { get; init; }
    public uint Eliminations { get; init; }
    public float Accuracy { get; init; }
    public uint Assists { get; init; }
    public uint WeaponDamage { get; init; }
    public uint OtherDamage { get; init; }
    public uint DamageToPlayers => WeaponDamage + OtherDamage;
    public uint Revives { get; init; }
    public uint DamageTaken { get; init; }
    public uint DamageToStructures { get; init; }
    public uint MaterialsGathered { get; init; }
    public uint MaterialsUsed { get; init; }
    public uint TotalTraveled { get; init; }
}
