using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>
/// On the space of a car, beside its <see cref="Asswipe.Shared.Components.Space.ShipComponent"/>: blocks with wheels are a small ship
/// while someone drives them. CarSpaceSystem makes and unmakes it, and CarDriveSystem moves it.
/// </summary>
public struct CarComponent : IComponent
{
    /// <summary>Its blocks.</summary>
    public Entity Grid;
    /// <summary>The way it drives, in its own axes.</summary>
    public BlockSide Forward;
    /// <summary>How far its front wheels are turned (degrees), how fast it goes forwards (m/s), and the engine's turns a minute (0: off).</summary>
    public float Steer, Speed, Revs;
    /// <summary>How far down the gas is (0..1).</summary>
    public float Gas;
    /// <summary>How hard it brakes, and how much its wheels slide instead of rolling (0..1).</summary>
    public float Brake, Slip;

    public CarComponent() => Grid = Entity.Null;
}

/// <summary>What only whoever decides knows about a car.</summary>
[NotReplicated]
public struct CarStateComponent : IComponent
{
    [YamlIgnore] public Asswipe.Shared.Data.Cars.CarEngine Engine;
    /// <summary>Seconds it hasn't moved, and seconds since it was last reported.</summary>
    [YamlIgnore] public float Still, Reported;
}
