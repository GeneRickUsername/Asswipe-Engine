using Asswipe.Shared.Network;
using Asswipe.Shared.Systems.Power;

namespace Asswipe.Shared.Components.Power;

/// <summary>
/// The electricity of a ship or station with pipes. Only whoever runs the world has it: the server, or single player.
/// See <see cref="ShipPowerSystem"/>.
/// </summary>
[NotReplicated]
public struct ShipPowerComponent : IComponent
{
    /// <summary>kW that all the cables on it ask for, and that its generators can give.</summary>
    public float Wanted, CouldMake;

    /// <summary>Share (0..1) of what is asked for that there is.</summary>
    public readonly float Share => CouldMake <= 0f ? 0f : Wanted <= CouldMake ? 1f : CouldMake / Wanted;
}

/// <summary>
/// A machine part (<c>- type: PowerCable</c>, beside a <c>MachineIndicator</c>) that brings the power of the ship its machine
/// stands in to the net it is on. When there is too little, every cable gives a lower level.
/// </summary>
public struct PowerCableComponent : IComponent
{
    /// <summary>kW it asks for while it is connected.</summary>
    public float Kilowatts = 1f;
    /// <summary>The level it gives with all the power it asks for.</summary>
    public float Level = 1.2f;

    /// <summary>What it gives now.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Gives;

    public PowerCableComponent() { }
}
