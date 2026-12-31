using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>What is in a fuel tank block (<c>- type: CarTank</c>, beside a FluidVessel). It stands in the middle of its block. See CarTankSystem.</summary>
public struct CarTankComponent : IComponent
{
    [YamlIgnore] public Entity Grid;
    [YamlIgnore] public int X, Y, Z;

    public CarTankComponent() => Grid = Entity.Null;
}
