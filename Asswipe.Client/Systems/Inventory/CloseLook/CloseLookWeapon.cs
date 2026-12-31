using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>Where a weapon that is looked at closely is held. Weapons are drawn where their grip is, and mirrored in the left hand.</summary>
public static class CloseLookWeapon
{
    /// <summary>The weapon's grip and the weapon's own turn in front of the eyes, and how far up it is (0 to 1).</summary>
    public static bool TryGrip(Entity e, WeaponDefinitionPrototype def, out Vector3D<double> grip, out Quaternion turn, out float weight)
    {
        (grip, turn, weight) = (default, Quaternion.Identity, 0f);
        if (!e.Has<LookingCloselyComponent>() || !e.Has<CharacterRigComponent>()) return false;
        var looking = e.Get<LookingCloselyComponent>();
        if (looking.Weight <= 0f || !SkeletonHierarchy.IsAlive(looking.Item) || !looking.Item.Has<CloseLookComponent>() ||
            !looking.Item.Has<WeaponItemComponent>() || looking.Item.Get<WeaponItemComponent>().Weapon != def.ID) return false;
        if (Hands.HandsSystem.Active(e) != looking.Hand) return false;
        bool lefty = NaturalWeaponsComponent.WieldsLeft(e);
        var rig = e.Get<CharacterRigComponent>();
        var look = looking.Item.Get<CloseLookComponent>();
        if (lefty) look = look.Mirrored();
        var camera = CloseLookView.Camera(e.Get<TransformComponent>(), looking.Eyes, rig.CloseLookTilt, in look, rig.ViewAspect);
        (var at, turn, _) = CloseLookView.Item(in camera, in look, Vector3.One);
        var on = def.FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero;
        grip = at + Vector3.Transform(lefty ? WeaponPlacementSystem.FlipX(on) : on, turn).ToDouble();
        weight = looking.Weight;
        return true;
    }

    /// <summary>The turn of the hand's socket on the grip of a weapon that is turned like this.</summary>
    public static Quaternion HandTurn(Entity e, WeaponDefinitionPrototype def, Quaternion weapon)
    {
        if (def.FindSocket(WeaponSocketKind.Grip) is not { } grip || grip.Rotation.LengthSquared() < 1e-8f) return weapon;
        var on = Quaternion.Normalize(grip.Rotation);
        return Quaternion.Normalize(Quaternion.Concatenate(NaturalWeaponsComponent.WieldsLeft(e) ? WeaponPlacementSystem.FlipX(on) : on, weapon));
    }
}
