using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Hands;

/// <summary>What system or action currently claims a hand or foot limb in the N-limb array.</summary>
public enum LimbUse : byte
{
    None = 0,
    HeldItem,
    WeaponSupport,
    MechanismDrag,
    Grapple,
    Climb,
    Machine,
    WoundClutch,
    CloseLook,
    Pedal,
}

/// <summary>
/// Dynamic N-arm array on a character: index 0 = primary left, index 1 = primary right, index 2..N = surgically grafted
/// or auxiliary arms. Automatically updated on <c>BodyPartAttachedEvent</c> / <c>BodyPartDetachedEvent</c>.
/// </summary>
public struct HandsComponent : IComponent
{
    [YamlIgnore] public Entity[] Hands = [];
    public HandsComponent() { }
}

public struct HandComponent : IComponent
{
    public bool Left;
    [YamlIgnore] public Entity Held = Entity.Null;
    [YamlIgnore] public LimbUse InUse;
    [YamlIgnore] public Entity UsedBy = Entity.Null;
    public HandComponent() { }
}

public struct ActiveHandComponent : IComponent
{
    [YamlIgnore] public Entity Hand = Entity.Null;
    public ActiveHandComponent() { }
}

/// <summary>
/// Dynamic N-leg/foot array on a character: index 0 = primary left, index 1 = primary right, index 2..N = auxiliary grafted legs.
/// </summary>
public struct FeetComponent : IComponent
{
    [YamlIgnore] public Entity[] Feet = [];
    public FeetComponent() { }
}

public struct FootComponent : IComponent
{
    public bool Left;
    [YamlIgnore] public LimbUse InUse;
    [YamlIgnore] public Entity UsedBy = Entity.Null;
    public FootComponent() { }
}
