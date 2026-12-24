using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Blocks;

/// <summary>
/// The air in and around a block grid (<c>- type: BlockAir</c>). Only whoever runs the world has it: the server, or single
/// player.
/// </summary>
[NotReplicated]
public struct BlockAirComponent : IComponent
{
    /// <summary>Pressure (kPa) sealed rooms start with.</summary>
    public float StartPressure = 101.325f;
    /// <summary>Pressure (kPa) outside. 0 is space. Near a planet, and aboard anything that moves, it is what is really there (<see cref="Systems.Atmosphere.OutsideAirSystem"/>).</summary>
    public float OutsidePressure = 0f;
    /// <summary>Degrees Celsius of the air outside, and its gases to their parts. Null: as in the rooms.</summary>
    public float? OutsideTemperature;
    public IReadOnlyDictionary<string, float>? OutsideGases;
    /// <summary>
    /// Degrees Celsius the outside of the hull settles at in vacuum. Empty space in shade is -270; sunlight near a planet
    /// like Earth makes it about 10.
    /// </summary>
    public float SpaceTemperature = -270f;

    public BlockAirComponent() { }
}

/// <summary>The zones of air in a grid with a <see cref="BlockAirComponent"/>.</summary>
[NotReplicated]
public struct AirMapComponent : IComponent
{
    public AirMap Map;
    /// <summary>Time (s) not yet stepped through.</summary>
    public float Waiting;
    public bool Backwards;
}

/// <summary>The blocks of a grid with a <see cref="BlockAirComponent"/>, in patches that share heat and pressure.</summary>
[NotReplicated]
public struct PatchMapComponent : IComponent
{
    public PatchMap Map;
    /// <summary>Time (s) not yet stepped through, for pressure and for heat.</summary>
    public float Waiting, HeatWaiting;
}
