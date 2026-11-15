namespace FortniteReplayReader.Models;

public sealed class WeaponData
{
    public bool? bIsEquippingWeapon { get; internal set; }
    public bool? bIsReloadingWeapon { get; internal set; }
    public string? WeaponName { get; internal set; }
    public float? LastFireTimeVerified { get; internal set; }
    public int? WeaponLevel { get; internal set; }
    public int? AmmoCount { get; internal set; }

    public uint? A { get; internal set; }
    public uint? B { get; internal set; }
    public uint? C { get; internal set; }
    public uint? D { get; internal set; }
}
