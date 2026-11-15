using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed record RebootVan
{
    public RebootVan()
    {
    }

    public RebootVan(SpawnMachineRepData spawnMachine)
    {
        ArgumentNullException.ThrowIfNull(spawnMachine);

        Id = spawnMachine.SpawnMachineRepDataHandle;
        Location = spawnMachine.Location;
        SpawnMachineState = spawnMachine.SpawnMachineState;
        SpawnMachineCooldownStartTime = spawnMachine.SpawnMachineCooldownStartTime;
        SpawnMachineCooldownEndTime = spawnMachine.SpawnMachineCooldownEndTime;
    }

    public int Id { get; init; }
    public FVector? Location { get; init; }
    public int SpawnMachineState { get; init; }
    public float SpawnMachineCooldownStartTime { get; init; }
    public float SpawnMachineCooldownEndTime { get; init; }
}
