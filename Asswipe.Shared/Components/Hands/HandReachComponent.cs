using Asswipe.Shared.Components.Inventory;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Hands;

public struct HandReachComponent : IComponent
{
    [YamlIgnore] public Entity Item;
    [YamlIgnore] public PickupSource? Source;
    [YamlIgnore] public float Duration;
    [YamlIgnore] public Entity[]? Grips;
    [YamlIgnore] public Vector3D<double> Target;
    [YamlIgnore] public float Progress;
    [YamlIgnore] public bool Dropping;
    [YamlIgnore] public bool Returning;
    public readonly bool Busy => Grips is { Length: > 0 };
}

public readonly record struct PickupSource(Entity Owner, Entity Hand, ContainerSlot? Slot);
