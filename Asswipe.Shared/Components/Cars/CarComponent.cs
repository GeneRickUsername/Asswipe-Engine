using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>
/// On the space of a drivable continuous craft, beside its <see cref="Asswipe.Shared.Components.Space.ShipComponent"/>.
/// CarSpaceSystem makes and unmakes it, and CarDriveSystem moves it.
/// </summary>
public struct CarComponent : IComponent
{
    /// <summary>Its root continuous hull/frame entity.</summary>
    public Entity Grid;
    /// <summary>The way it drives, in its own axes.</summary>
    public CardinalSide Forward;
    /// <summary>How far its front wheels are turned (degrees), how fast it goes forwards (m/s), and the engine's turns a minute (0: off).</summary>
    public float Steer, Speed, Revs;
    /// <summary>How far down the gas is (0..1).</summary>
    public float Gas;
    /// <summary>How hard it brakes, and how much its wheels slide instead of rolling (0..1).</summary>
    public float Brake, Slip;

    // The one nearby player solving chassis contacts. Zero leaves the car on the server.
    public uint Solver, Lease;
    public float SteeringInput, DriveTorque, SignedGas;
    public bool Powered, Sleeping;

    public CarComponent() => Grid = Entity.Null;
}

/// <summary>What only whoever decides knows about a car.</summary>
[NotReplicated]
public struct CarStateComponent : IComponent
{
    [YamlIgnore] public Asswipe.Shared.Data.Cars.CarEngine Engine;
    /// <summary>Seconds it hasn't moved, and seconds since it was last reported.</summary>
    [YamlIgnore] public float Still, Reported;
    [YamlIgnore] public bool AwaitingColliders;
    [YamlIgnore] public double ReceivedAt, RetryAt, OfferedAt;
    [YamlIgnore] public uint Sequence;
    [YamlIgnore] public bool Grounded, Coupled;
    [YamlIgnore] public int Around;
}
