using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>Lays a magazine in the hand the way the hand has it at the weapon's MagazineGrip socket.</summary>
public sealed class MagazineHoldSystem : EntitySystem
{
    [Event]
    public void OnPickup(Entity owner, ref ItemPickedUpEvent ev)
    {
        if (ev.Item.Has<MagazineItemComponent>()) Lay(owner, ev.Item);
    }

    public void Lay(Entity owner, Entity item)
    {
        var magazine = item.Get<MagazineItemComponent>();
        if (!owner.Has<HandSocketsComponent>() || !SkeletonHierarchy.TryGetParent(item, out var hand) || !hand.Has<BoneComponent>() ||
            Proto.TryIndex<WeaponDefinitionPrototype>(magazine.Weapon) is not { } def || def.FindSocket(WeaponSocketKind.MagazineGrip) is not { } grip ||
            owner.Get<HandSocketsComponent>().Find(hand.Get<BoneComponent>().BoneName, grip.Hand) is not { } palm) return;
        // The weapon's frame in the hand's, from the two sockets that lie on each other.
        // The hand that fires a gun holds the magazine as in a mirror: it loads a gun that is in the other hand.
        bool mirrored = hand.Get<BoneComponent>().BoneName == def.HandBone;
        Vector3 at = mirrored ? WeaponPlacementSystem.FlipX(grip.Position) : grip.Position, center = mirrored ? WeaponPlacementSystem.FlipX(magazine.Center) : magazine.Center;
        var on = Quaternion.Normalize(mirrored ? WeaponPlacementSystem.FlipX(grip.Rotation) : grip.Rotation);
        var turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(on), Quaternion.Normalize(palm.Rotation)));
        ref var t = ref item.Get<TransformComponent>();
        t.Rotation = turn;
        t.Position = (palm.Position + Vector3.Transform(center - at, turn)).ToDouble();
    }
}
