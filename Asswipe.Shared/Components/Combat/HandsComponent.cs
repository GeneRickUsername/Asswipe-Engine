using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// The hands of a body: the two hand bone entities and the item entity each one holds (<see cref="Entity.Null"/> = empty).
/// A hand holds any item. One with a weapon component fights with that weapon's own data; anything else it holds counts as
/// an improvised weapon. A two-handed weapon holds both hands. Filled in on first use (the hand bones are looked up by name).
/// </summary>
public struct HandsComponent : IComponent
{
    [YamlIgnore] public Entity LeftHand;
    [YamlIgnore] public Entity RightHand;
    [YamlIgnore] public Entity HeldLeft;
    [YamlIgnore] public Entity HeldRight;
    /// <summary>The item the fighter fights with (the weapon in hand), held in the hand or hands it needs.</summary>
    [YamlIgnore] public Entity Wielded;
    /// <summary>Which hand is active: it takes what is grabbed first.</summary>
    [YamlIgnore] public bool ActiveLeft;
    [YamlIgnore] public bool Resolved;
    /// <summary>Weapon used with an empty hand (fists, claws). Authored on the body (<c>- type: Hands</c>).</summary>
    public ProtoId<CombatWeaponPrototype> Unarmed;
    /// <summary>A shield carried on the off arm, guarding alongside one-handed weapons (empty = none).</summary>
    public ProtoId<CombatWeaponPrototype> Offhand;

    /// <summary>The body's empty-hand weapon (Fists unless its hands say otherwise).</summary>
    public static ProtoId<CombatWeaponPrototype> UnarmedOf(Entity e) =>
        e.Has<HandsComponent>() ? e.Get<HandsComponent>().Unarmed : (ProtoId<CombatWeaponPrototype>)"Fists";

    /// <summary>The shield on the body's off arm (invalid when it has none).</summary>
    public static ProtoId<CombatWeaponPrototype> OffhandOf(Entity e) =>
        e.Has<HandsComponent>() ? e.Get<HandsComponent>().Offhand : default;

    public HandsComponent()
    {
        LeftHand = Entity.Null; RightHand = Entity.Null;
        HeldLeft = Entity.Null; HeldRight = Entity.Null; Wielded = Entity.Null;
        Resolved = false;
        Unarmed = "Fists";
        Offhand = default;
    }
}
