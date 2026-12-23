using Asswipe.Shared.Blocks;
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
    /// <summary>Pressure (kPa) outside. 0 is space.</summary>
    public float OutsidePressure = 0f;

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
