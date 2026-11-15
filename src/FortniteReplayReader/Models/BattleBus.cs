using FortniteReplayReader.Models.NetFieldExports;
using Unreal.Core.Models;

namespace FortniteReplayReader.Models;

public sealed record BattleBus
{
    public BattleBus()
    {
    }

    public BattleBus(Aircraft aircraft)
    {
        ArgumentNullException.ThrowIfNull(aircraft);

        AircraftIndex = aircraft.AircraftIndex;
        FlightStartLocation = aircraft.FlightStartLocation;
        FlightStartRotation = aircraft.FlightStartRotation;
        FlightSpeed = aircraft.FlightSpeed;
        TimeTillFlightEnd = aircraft.TimeTillFlightEnd;
        TimeTillDropStart = aircraft.TimeTillDropStart;
        TimeTillDropEnd = aircraft.TimeTillDropEnd;
        ReplicatedFlightTimestamp = aircraft.ReplicatedFlightTimestamp;
    }

    public uint AircraftIndex { get; init; }
    public string? Skin { get; init; }
    public FVector? FlightStartLocation { get; init; }
    public FRotator? FlightStartRotation { get; init; }
    public float FlightSpeed { get; init; }
    public float TimeTillFlightEnd { get; init; }
    public float TimeTillDropStart { get; init; }
    public float TimeTillDropEnd { get; init; }
    public float ReplicatedFlightTimestamp { get; init; }
}
