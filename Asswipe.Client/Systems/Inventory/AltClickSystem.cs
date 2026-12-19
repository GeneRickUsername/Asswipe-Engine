using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Alt takes the mouse: while it is held a click is an interaction, not an attack. Clicking a thing on the floor within
/// arm's reach takes it in the active hand (a free hand is needed); a worn container (belt, holster) puts the weapon in hand away, or draws what it holds when the hand is empty; clicking
/// the floor with something in hand drops it there; clicking nothing else does nothing. X switches the active hand. The same operations the AI uses
/// (<see cref="Asswipe.Client.Systems.Combat.CombatActionSystem.TryPickUp"/>, draw and stow), with no menu.
/// </summary>
public sealed class AltClickSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    /// <summary>How near (m) the cursor's line must pass to a worn slot to pick it.</summary>
    public const float WornRadius = 0.3f;

    /// <summary>How near (m) the cursor's line must pass to an item to pick it.</summary>
    public const float ClickRadius = 0.6f;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<HandsComponent, CombatActionComponent, CombatMovementComponent>();
    private static readonly QueryDescription FloorItems = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();

    [Dependency] private Asswipe.Client.Systems.Combat.CombatActionSystem _combat = default!;

    private Entity LocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    public override void Update(float deltaTime)
    {
        bool switchHand = InputActions.IsPressed(GameAction.SwitchHand);
        bool click = InputActions.IsDown(GameAction.Interact) && InputActions.IsPressed(GameAction.Attack);
        if (!switchHand && !click) return;
        var player = LocalPlayer();
        if (player == Entity.Null) return;
        if (switchHand) _combat.SwitchHand(player);
        if (!click) return;

        Entity target = Entity.Null;
        bool haveRay = EditorViewport.TryMouseRay(out var origin, out var dir);
        if (haveRay)
        {
            float best = ClickRadius;
            Core.World.Query(in FloorItems, (Entity it, ref TransformComponent t) =>
            {
                Vector3 rel = (t.Position - origin).ToFloat();
                float along = Vector3.Dot(rel, dir);
                if (along < 0f) return;
                float miss = Vector3.Cross(dir, rel).Length();
                if (miss < best) { best = miss; target = it; }
            });
        }
        if (target != Entity.Null) { _combat.TryPickUp(player, target); return; }
        // A worn container (a belt slot, a holster): click it with a weapon in hand to put the weapon away, or with an empty
        // hand to draw what it holds. Clicking nothing does nothing.
        if (haveRay && WornSlotUnderCursor(player, origin, dir, out int slot)) { UseWornSlot(player, slot); return; }
        // The floor: with something in hand, clicking the ground within reach drops it there.
        if (haveRay && GroundUnderCursor(player, origin, dir, out var ground)) _combat.DropHeld(player, ground);
    }

    /// <summary>Where the cursor's line meets the ground (the plane at the feet), within arm's reach of the player.</summary>
    private static bool GroundUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Vector3D<double> point)
    {
        point = default;
        if (!player.Has<TransformComponent>() || dir.Y > -1e-3f) return false;
        var feet = player.Get<TransformComponent>().Position;
        double t = (feet.Y - origin.Y) / dir.Y;
        if (t <= 0) return false;
        point = new Vector3D<double>(origin.X + dir.X * t, feet.Y, origin.Z + dir.Z * t);
        return (point - feet).Length <= Asswipe.Client.Systems.Combat.CombatActionSystem.PickupReach;
    }

    private bool WornSlotUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out int slotIndex)
    {
        slotIndex = -1;
        if (!player.Has<HolsterComponent>() || !player.Has<TransformComponent>()) return false;
        var rot = player.Get<TransformComponent>().Rotation;
        var slots = player.Get<HolsterComponent>().Slots;
        float best = WornRadius;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (!Asswipe.Client.Systems.Combat.HolsterSystem.TryBone(player, string.IsNullOrWhiteSpace(slot.Bone) ? "hips" : slot.Bone, out var bone)) continue;
            var at = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() + Vector3.Transform(slot.Position, rot).ToDouble();
            Vector3 rel = (at - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) continue;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; slotIndex = i; }
        }
        return slotIndex >= 0;
    }

    private void UseWornSlot(Entity player, int slotIndex)
    {
        if (_combat.IsArmed(player))
        {
            // A full container refuses: with no slot for the weapon in hand it stays in the hand.
            var held = player.Get<HandsComponent>();
            var slotOf = player.Get<HolsterComponent>().Assigned;
            if (slotOf != null && held.Current >= 0 && held.Current < slotOf.Length && slotOf[held.Current] < 0) return;
            _combat.RequestStow(player);
            return;
        }
        // Empty hand: draw the weapon this slot holds.
        ref var l = ref player.Get<HandsComponent>();
        var assigned = player.Get<HolsterComponent>().Assigned;
        if (assigned == null) return;
        for (int i = 0; i < l.Count && i < assigned.Length; i++)
            if (assigned[i] == slotIndex && l.IdAt(i) is { } id) { _combat.RequestDraw(player, id); return; }
    }
}
