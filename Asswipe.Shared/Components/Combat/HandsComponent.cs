using Arch.Core;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The hands of a body: the two hand bone entities and the item entity each one holds (<see cref="Entity.Null"/> = empty).
/// A hand holds any item. One with a weapon component fights with that weapon's own data; anything else it holds counts as
/// an improvised weapon. A two-handed weapon holds both hands. Filled in on first use (the hand bones are looked up by name).
/// </summary>
public struct HandsComponent : IComponent
{
    public Entity LeftHand;
    public Entity RightHand;
    public Entity HeldLeft;
    public Entity HeldRight;
    /// <summary>The item the fighter fights with (the weapon in hand), held in the hand or hands it needs.</summary>
    public Entity Wielded;
    /// <summary>Which hand is active: it takes what is grabbed first.</summary>
    public bool ActiveLeft;
    public bool Resolved;

    public HandsComponent()
    {
        LeftHand = Entity.Null; RightHand = Entity.Null;
        HeldLeft = Entity.Null; HeldRight = Entity.Null; Wielded = Entity.Null;
        Resolved = false;
    }
}
