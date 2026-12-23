using Arch.Core.Extensions;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory;

public sealed class WearSystem : EntitySystem
{
    [Dependency] private ArmorPieceSystem _armor = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private HandsSystem _hands = default!;

    public bool WearPoint(Entity actor, Entity item, out Vector3D<double> point)
    {
        point = default;
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<ArmorPieceComponent>() ||
            !actor.Has<ArmorSocketsComponent>()) return false;
        var piece = item.Get<ArmorPieceComponent>();
        var socket = actor.Get<ArmorSocketsComponent>().Find(piece.Socket);
        if (socket == null || SkeletonHierarchy.IsAlive(piece.Wearer)) return false;
        if (actor.Has<WornArmorComponent>() && actor.Get<WornArmorComponent>().Pieces is { } worn)
            foreach (var other in worn)
                if (SkeletonHierarchy.IsAlive(other) && other.Has<ArmorPieceComponent>() &&
                    other.Get<ArmorPieceComponent>().Socket == socket.Name) return false;
        return SocketPoint(actor, socket, out point);
    }

    public bool SocketPoint(Entity actor, ArmorSocket socket, out Vector3D<double> point)
    {
        point = default;
        if (!HolsterSystem.TryBone(actor, socket.Bone, out _)) return false;
        var fit = new ArmorPieceComponent
        {
            Wearer = actor, WornBone = socket.Bone, WornOffset = socket.Offset,
            WornRotation = socket.SafeRotation
        };
        return _armor.TryWornPose(in fit, out point, out _);
    }

    [Event]
    public void OnWear(Entity<ArmorSocketsComponent> body, ref ItemInteractionEvent ev)
    {
        var actor = body.Owner;
        if (ev.Handled || ev.Source?.Action != PickupAction.Wear || actor != ev.Actor ||
            ev.Target != actor || !WearPoint(actor, ev.Tool, out _)) return;
        var socket = body.Comp.Find(ev.Tool.Get<ArmorPieceComponent>().Socket)!;
        if (!_hands.LetGo(actor, ev.Tool)) return;
        _armor.Wear(actor, ev.Tool, socket.Bone, socket.Offset, socket.SafeRotation, socket.SafeScale);
        _inventory.Track(actor).PiecesBySocket[socket.Name] = ev.Tool;
        if (ev.Tool.Has<ContainerComponent>())
        {
            var slots = ev.Tool.Get<ContainerComponent>().Slots;
            for (int i = 0; i < slots.Count; i++)
            {
                var item = slots[i].Item;
                if (!SkeletonHierarchy.IsAlive(item)) continue;
                var weapon = item.Has<WeaponItemComponent>()
                    ? Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;
                _inventory.TrackSlot(actor, ev.Tool, i, item, weapon);
            }
        }
        ev.Handled = true;
    }
}
