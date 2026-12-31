using Asswipe.Shared.Components.Inventory;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Hands;

public struct HandReachComponent : IComponent
{
    [YamlIgnore] public Entity Item;
    [YamlIgnore] public HeldInteraction? Interaction;
    [YamlIgnore] public PickupSource? Source;
    [YamlIgnore] public float Duration;
    [YamlIgnore] public Entity[]? Grips;
    [YamlIgnore] public Vector3D<double> Target;
    [YamlIgnore] public System.Numerics.Quaternion TargetRotation;
    [YamlIgnore] public bool HasTargetRotation;
    [YamlIgnore] public System.Numerics.Quaternion RawWeaponRotation;
    [YamlIgnore] public bool HasRawWeaponRotation;
    [YamlIgnore] public float Progress;
    [YamlIgnore] public bool Dropping;
    [YamlIgnore] public bool Returning;
    [YamlIgnore] public bool SwitchingHands;
    /// <summary>Phase 2 of a belt/scabbard draw: item is already in hand at the socket and sliding out along <see cref="DrawAxis"/>.</summary>
    [YamlIgnore] public bool DrawingOut;
    [YamlIgnore] public System.Numerics.Vector3 DrawAxis;
    [YamlIgnore] public float DrawLength;
    [YamlIgnore] public float DrawDuration;
    /// <summary>Rig-local scabbard/slot origin, rotation, and bore axis so drawing while walking/turning stays locked to the hip.</summary>
    [YamlIgnore] public System.Numerics.Vector3 DrawLocalOrigin;
    [YamlIgnore] public System.Numerics.Quaternion DrawLocalRotation;
    [YamlIgnore] public System.Numerics.Vector3 DrawLocalAxis;
    [YamlIgnore] public float DrawMassKg;
    [YamlIgnore] public bool DrawIsBlade;
    public readonly bool Busy => Grips is { Length: > 0 };
}

public readonly record struct HeldInteraction(Entity Tool, Entity Hand, int X, int Y);
public enum PickupAction { Grab, Open, Close, RemoveWear, GridTake, Wear, UseWorn, GridStore }

public readonly record struct PickupSource(Entity Owner, Entity Hand, ContainerSlot? Slot, PickupAction Action = PickupAction.Grab, Entity Bag = default)
{
    public bool FromHand => Action == PickupAction.Grab && Slot == null;
}
