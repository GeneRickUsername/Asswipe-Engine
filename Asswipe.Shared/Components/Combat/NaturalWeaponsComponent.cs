using Asswipe.Shared.Components.Hands;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Innate attacks and off-arm protection.</summary>
public struct NaturalWeaponsComponent : IComponent
{
    public const string DefaultLeftBone = "hand.L", DefaultRightBone = "hand.R";
    /// <summary>Weapon used with an empty hand (fists, claws). Authored on the body (<c>- type: NaturalWeapons</c>).</summary>
    public ProtoId<CombatWeaponPrototype> Unarmed;
    /// <summary>A shield carried on the off arm, guarding alongside one-handed weapons (empty = none).</summary>
    public ProtoId<CombatWeaponPrototype> Offhand;

    /// <summary>The body's empty-hand weapon (Fists unless its hands say otherwise).</summary>
    public static ProtoId<CombatWeaponPrototype> UnarmedOf(Entity e) =>
        e.Has<NaturalWeaponsComponent>() ? e.Get<NaturalWeaponsComponent>().Unarmed : (ProtoId<CombatWeaponPrototype>)"Fists";

    /// <summary>Whether the wielded one-handed weapon is held in the left hand alone (a lefty: its animations mirror).</summary>
    public static bool WieldsLeft(Entity e)
    {
        var held = new WeaponView(e).Held;
        if (!SkeletonHierarchy.IsAlive(held) || !e.Has<HandsComponent>()) return false;
        int count = 0;
        bool left = false;
        foreach (var hand in e.Get<HandsComponent>().Hands ?? [])
        {
            if (!SkeletonHierarchy.IsAlive(hand) || !hand.Has<HandComponent>() || hand.Get<HandComponent>().Held != held) continue;
            count++;
            left = hand.Get<HandComponent>().Left;
        }
        return count == 1 && left;
    }

    /// <summary>Whether the body's animations (guards, strikes) mirror: a one-handed weapon in the left hand alone, or, bare-handed,
    /// the left hand being the active one (switch hand).</summary>
    public static bool LeadsLeft(Entity e)
    {
        var held = new WeaponView(e).Held;
        if (held != Entity.Null) return WieldsLeft(e);
        if (!e.Has<ActiveHandComponent>()) return false;
        var hand = e.Get<ActiveHandComponent>().Hand;
        return SkeletonHierarchy.IsAlive(hand) && hand.Has<HandComponent>() && hand.Get<HandComponent>().Left;
    }

    /// <summary>The hand bone a weapon's hand name means on this body: hand.R becomes hand.L (and back) for a lefty.</summary>
    public static string HandBoneOf(Entity e, string bone) =>
        !WieldsLeft(e) ? bone : bone == "hand.R" ? "hand.L" : bone == "hand.L" ? "hand.R" : bone;

    /// <summary>The shield on the body's off arm (invalid when it has none).</summary>
    public static ProtoId<CombatWeaponPrototype> OffhandOf(Entity e) =>
        e.Has<NaturalWeaponsComponent>() ? e.Get<NaturalWeaponsComponent>().Offhand : default;


    public NaturalWeaponsComponent() { Unarmed = "Fists"; }
}

public struct StartingWeaponComponent : IComponent
{
    public string Weapon;
}
